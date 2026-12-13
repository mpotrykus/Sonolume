using System.Linq;
using Sonolume.Engine.Input;
using Sonolume.Engine.Mappings;
using Sonolume.Engine.Model;
using Xunit;

namespace Sonolume.Engine.Tests;

public class DefaultMacrosTests
{
    [Fact]
    public void Sync_ReplacesStaleMacroMappingsWithCurrentConvention()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "strip", Name = "Strip" });

        // Simulate a project saved under an earlier macro layout (e.g. a hand-picked note driving Hue directly,
        // no Select-mode Effect Type/Blend notes) that predates today's fixed per-octave convention.
        project.Mappings.Add(new Mapping
        {
            Id = "macro:param:Hue:Zone:strip",
            Source = SourceAddress.Note(99),
            Target = TargetRef.Zone("strip"),
            Param = ParamId.Hue,
            Mode = MappingMode.Set,
        });

        DefaultMacros.Sync(project);

        var target = TargetRef.Zone("strip");

        var typeSource = DefaultMacros.EffectTypeSourceOf(project, target);
        Assert.NotNull(typeSource);
        Assert.Equal(MappingMode.Select, project.Mappings.Single(m => m.Id == "macro:type:Zone:strip").Mode);

        var hueSource = DefaultMacros.ParamSourceOf(project, target, ParamId.Hue);
        Assert.NotNull(hueSource);
        Assert.NotEqual(99, hueSource!.Value.Number);
    }

    [Fact]
    public void For_GivesEachTargetOneNote_AndEachRoleItsOwnChannel()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "a", Name = "A" });
        project.AddZone(new Zone { Id = "b", Name = "B" });
        DefaultMacros.Sync(project);

        foreach (var t in new[] { TargetRef.Zone("a"), TargetRef.Zone("b") })
        {
            var mine = project.Mappings.Where(m => m.Target == t).ToList();
            Assert.Single(mine.Select(m => m.Source.Number).Distinct());
            Assert.Equal(mine.Count, mine.Select(m => m.Source.Channel).Distinct().Count());
        }

        var hueA = DefaultMacros.ParamSourceOf(project, TargetRef.Zone("a"), ParamId.Hue)!.Value;
        var hueB = DefaultMacros.ParamSourceOf(project, TargetRef.Zone("b"), ParamId.Hue)!.Value;
        Assert.Equal(hueA.Channel, hueB.Channel);
        Assert.NotEqual(hueA.Number, hueB.Number);
    }

    [Fact]
    public void For_SkipsNote_ThatAnotherTargetsKeyAlreadyUses()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "kick", Name = "Kick" });
        project.Mappings.Add(new Mapping
        {
            Id = "key-1",
            Source = SourceAddress.Note(1, 5),
            Target = TargetRef.Zone("kick"),
            Param = ParamId.EffectIntensity,
            Mode = MappingMode.Gate,
        });

        project.AddZone(new Zone { Id = "snare", Name = "Snare" });
        DefaultMacros.Sync(project);

        Assert.Equal(1, DefaultMacros.EffectTypeSourceOf(project, TargetRef.Zone("kick"))!.Value.Number);
        Assert.NotEqual(1, DefaultMacros.EffectTypeSourceOf(project, TargetRef.Zone("snare"))!.Value.Number);
    }

    [Fact]
    public void Sync_PinsTheKeyToItsTargetsNoteOnTheKeyChannel()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "strip", Name = "Strip" });
        project.Mappings.Add(new Mapping
        {
            Id = "key", Source = SourceAddress.Note(40, SourceAddress.Any), Target = TargetRef.Zone("strip"), Mode = MappingMode.Gate,
        });
        DefaultMacros.Sync(project);

        var target = TargetRef.Zone("strip");
        Assert.Equal(40, DefaultMacros.EffectTypeSourceOf(project, target)!.Value.Number);
        Assert.Equal(SourceAddress.Note(40, DefaultMacros.KeyChannel), project.Mappings.Single(m => m.Id == "key").Source);
        Assert.Equal(DefaultMacros.KeySourceOf(project, target), project.Mappings.Single(m => m.Id == "key").Source);
    }

    [Fact]
    public void MoveTo_SwapsWithTheTargetThatOwnsTheNote()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "a", Name = "A" });
        project.AddZone(new Zone { Id = "b", Name = "B" });
        DefaultMacros.Sync(project);
        var a = TargetRef.Zone("a");
        var b = TargetRef.Zone("b");
        int noteA = DefaultMacros.EffectTypeSourceOf(project, a)!.Value.Number;
        int noteB = DefaultMacros.EffectTypeSourceOf(project, b)!.Value.Number;

        DefaultMacros.MoveTo(project, a, noteB);

        Assert.Equal(noteB, DefaultMacros.EffectTypeSourceOf(project, a)!.Value.Number);
        Assert.Equal(noteA, DefaultMacros.EffectTypeSourceOf(project, b)!.Value.Number);
    }

    [Fact]
    public void KeySourceOf_IsTheTargetsNoteOnTheKeyChannel()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "strip", Name = "Strip" });
        DefaultMacros.Sync(project);

        var target = TargetRef.Zone("strip");
        var key = DefaultMacros.KeySourceOf(project, target)!.Value;
        var type = DefaultMacros.EffectTypeSourceOf(project, target)!.Value;

        Assert.Equal(DefaultMacros.KeyChannel, key.Channel);
        Assert.Equal(type.Number, key.Number);
    }

    [Fact]
    public void Sync_IsIdempotent_OnceATargetsKeyMappingSitsOnItsNote()
    {
        var project = Project.CreateEmpty();
        project.AddZone(new Zone { Id = "strip", Name = "Strip" });
        DefaultMacros.Sync(project);

        var target = TargetRef.Zone("strip");
        var key = DefaultMacros.KeySourceOf(project, target)!.Value;
        // A Key mapping - like SonolumeSession.AddZone/Project.CreateDefault add - placed right on the note
        // Sync itself just derived, exactly as it would exist in a saved-and-reloaded project.
        project.Mappings.Add(new Mapping
        {
            Id = "key-strip",
            Source = key,
            Target = target,
            Param = ParamId.EffectIntensity,
            Mode = MappingMode.Gate,
        });
        var typeBefore = DefaultMacros.EffectTypeSourceOf(project, target)!.Value;

        DefaultMacros.Sync(project); // simulates a reload (Engine's constructor/LoadProject call this too)

        Assert.Equal(typeBefore, DefaultMacros.EffectTypeSourceOf(project, target)!.Value);
        Assert.Equal(key, DefaultMacros.KeySourceOf(project, target)!.Value);
    }
}
