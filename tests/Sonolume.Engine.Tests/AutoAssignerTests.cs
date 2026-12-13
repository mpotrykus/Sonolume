using System.Linq;
using Sonolume.Engine.Effects;
using Sonolume.Engine.Input;
using Sonolume.Engine.Mappings;
using Sonolume.Engine.Model;
using Xunit;

namespace Sonolume.Engine.Tests;

public class AutoAssignerTests
{
    private static Mapping Key(string id, TargetRef t, int note, int channel, string effect = "solid") => new()
    {
        Id = id, Source = SourceAddress.Note(note, channel), Target = t, Mode = MappingMode.Gate, EffectId = effect,
    };

    private static Project DeskProject()
    {
        var p = Project.CreateEmpty();
        p.Groups.Add(new Group { Id = "desk", Name = "Desk" });
        p.Groups.Add(new Group { Id = "top", Name = "Desk Top" });
        p.Groups.Add(new Group { Id = "spk", Name = "Speakers" });
        p.AddZone(new Zone { Id = "t-right", Name = "Desk Top Right", GroupIds = { "desk", "top" } });
        p.AddZone(new Zone { Id = "t-left", Name = "Desk Top Left", GroupIds = { "desk", "top" } });
        p.AddZone(new Zone { Id = "b", Name = "Desk Bottom", GroupIds = { "desk" } });
        p.AddZone(new Zone { Id = "s", Name = "Speaker", GroupIds = { "spk" } });
        return p;
    }

    private static int NoteOf(Project p, TargetRef t) => DefaultMacros.EffectTypeSourceOf(p, t)!.Value.Number;

    [Fact]
    public void NotesFollowTheHierarchy_ParentFirstThenSubGroupsThenZones_ClustersContiguous()
    {
        var p = DeskProject();
        AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        Assert.Equal(0, NoteOf(p, TargetRef.Group("desk")));
        Assert.Equal(1, NoteOf(p, TargetRef.Group("top")));
        Assert.Equal(2, NoteOf(p, TargetRef.Zone("b")));
        Assert.Equal(3, NoteOf(p, TargetRef.Zone("t-left")));
        Assert.Equal(4, NoteOf(p, TargetRef.Zone("t-right")));
        Assert.Equal(5, NoteOf(p, TargetRef.Group("spk")));
        Assert.Equal(6, NoteOf(p, TargetRef.Zone("s")));
    }

    [Fact]
    public void KeepsAnExistingKeyNoteAndMovesTheMacrosToIt()
    {
        var p = DeskProject();
        p.Mappings.Add(Key("k", TargetRef.Zone("b"), 72, 5));
        AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        Assert.Equal(72, NoteOf(p, TargetRef.Zone("b")));
        var key = p.Mappings.Single(m => m.Id == "k");
        Assert.Equal(SourceAddress.Note(72, DefaultMacros.KeyChannel), key.Source);
    }

    [Fact]
    public void TwoKeysClaimingTheSameNote_FirstKeepsItAndTheOtherIsMoved()
    {
        var p = DeskProject();
        p.Mappings.Add(Key("k1", TargetRef.Zone("t-left"), 24, 0));
        p.Mappings.Add(Key("k2", TargetRef.Zone("t-right"), 24, 0));
        var report = AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        Assert.Equal(24, NoteOf(p, TargetRef.Zone("t-left")));
        Assert.NotEqual(24, NoteOf(p, TargetRef.Zone("t-right")));
        Assert.NotEmpty(report.Notes);
    }

    [Fact]
    public void AnyChannelKey_IsPinnedToAChannelAndReported()
    {
        var p = DeskProject();
        p.Mappings.Add(Key("k", TargetRef.Zone("s"), 36, SourceAddress.Any));
        var report = AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        Assert.Equal(DefaultMacros.KeyChannel, p.Mappings.Single(m => m.Id == "k").Source.Channel);
        Assert.Contains(report.Notes, n => n.Contains("any-channel"));
    }

    [Fact]
    public void EveryTargetEndsUpOnItsOwnNote_WithItsKeyOnTheKeyChannel()
    {
        var p = DeskProject();
        p.Mappings.Add(Key("k", TargetRef.Zone("b"), 7, 2));
        AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        var targets = p.Zones.Select(z => TargetRef.Zone(z.Id)).Concat(p.Groups.Select(g => TargetRef.Group(g.Id))).ToList();
        Assert.Equal(targets.Count, targets.Select(t => NoteOf(p, t)).Distinct().Count());
        foreach (var t in targets)
        {
            var key = p.Mappings.Single(m => m.Target == t && m.Mode == MappingMode.Gate);
            Assert.Equal(SourceAddress.Note(NoteOf(p, t), DefaultMacros.KeyChannel), key.Source);
        }
    }

    [Fact]
    public void UngroupedSameNamedZonesGetOneGroup()
    {
        var p = Project.CreateEmpty();
        p.AddZone(new Zone { Id = "a", Name = "Ram" });
        p.AddZone(new Zone { Id = "b", Name = "Ram" });
        p.AddZone(new Zone { Id = "c", Name = "Fan" });
        AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        var group = Assert.Single(p.Groups);
        Assert.Equal("Ram", group.Name);
        Assert.Contains(group.Id, p.FindZone("a")!.GroupIds);
        Assert.Contains(group.Id, p.FindZone("b")!.GroupIds);
        Assert.Empty(p.FindZone("c")!.GroupIds);
    }

    [Fact]
    public void NewKeysSeedTheirEffectFromGroupMatesThenFromTheName()
    {
        var p = Project.CreateEmpty();
        p.Groups.Add(new Group { Id = "g", Name = "G" });
        p.AddZone(new Zone { Id = "a", Name = "A", GroupIds = { "g" } });
        p.AddZone(new Zone { Id = "b", Name = "B", GroupIds = { "g" } });
        p.AddZone(new Zone { Id = "kick", Name = "Kick" });
        p.Mappings.Add(Key("ka", TargetRef.Zone("a"), 0, 0, FlashEffect.TypeName));
        AutoAssigner.Run(p, AutoAssignMode.KeepKeys);

        Assert.Equal(FlashEffect.TypeName, p.Mappings.Single(m => m.Target == TargetRef.Zone("b") && m.Mode == MappingMode.Gate).EffectId);
        Assert.Equal(PulseEffect.TypeName, p.Mappings.Single(m => m.Target == TargetRef.Zone("kick") && m.Mode == MappingMode.Gate).EffectId);
    }

    [Fact]
    public void Relayout_IgnoresExistingKeys()
    {
        var p = DeskProject();
        p.Mappings.Add(Key("k", TargetRef.Zone("b"), 72, 5));
        AutoAssigner.Run(p, AutoAssignMode.Relayout);

        Assert.Equal(2, NoteOf(p, TargetRef.Zone("b")));
        Assert.Equal(SourceAddress.Note(2, DefaultMacros.KeyChannel), p.Mappings.Single(m => m.Id == "k").Source);
    }

    [Fact]
    public void Repack_KeepsTheFlatOrder()
    {
        var p = DeskProject();
        AutoAssigner.Run(p, AutoAssignMode.Repack);
        Assert.Equal(0, NoteOf(p, TargetRef.Zone("t-right")));
    }
}
