using System.Linq;
using System.Text.RegularExpressions;
using Group = Sonolume.Engine.Model.Group;
using Sonolume.Engine.Effects;
using Sonolume.Engine.Input;
using Sonolume.Engine.Model;

namespace Sonolume.Engine.Mappings;

public enum AutoAssignMode
{
    /// <summary>Hierarchy layout, but any Key already on a free octave root stays put and the macros move to it.</summary>
    KeepKeys,
    /// <summary>Hierarchy layout from scratch; every Key moves onto its target's new octave.</summary>
    Relayout,
    /// <summary>Flat: every zone (topmost first), then every group, in list order. See <see cref="DefaultMacros.AssignInOrder"/>.</summary>
    Repack,
}

public sealed class AutoAssignReport
{
    public List<string> Notes { get; } = new();
}

/// <summary>Layout-aware auto-assign. Instead of packing targets flat by z-order, it reads the group hierarchy
/// (a group whose members are a subset of another's is its child), gives each top-level group's cluster its own
/// MIDI channel(s) - the group first, then its sub-groups, then its zones in left/right/front/back order - and
/// keeps any Key the user already placed on a free octave root, moving the macros to it instead of the Key to
/// the macros. See <see cref="Run"/>.</summary>
public static class AutoAssigner
{
    private const int NotesPerOctave = 12;
    private const int OctavesPerChannel = 128 / NotesPerOctave;
    private const int ChannelCount = 16;
    private const int SlotCount = ChannelCount * OctavesPerChannel;

    private static readonly Dictionary<string, int> PositionRank = new()
    {
        ["left"] = 0, ["l"] = 0, ["right"] = 1, ["r"] = 1, ["front"] = 2, ["back"] = 3, ["rear"] = 3, ["top"] = 4, ["bottom"] = 5,
    };

    public static AutoAssignReport Run(Project project, AutoAssignMode mode = AutoAssignMode.KeepKeys)
    {
        var report = new AutoAssignReport();
        if (mode == AutoAssignMode.Repack)
        {
            DefaultMacros.AssignInOrder(project);
            return report;
        }

        GroupSameNamedZones(project, report);
        var clusters = BuildClusters(project);
        var all = clusters.SelectMany(c => c).ToList();

        var slotOf = new Dictionary<TargetRef, int>();
        var taken = new bool[SlotCount];

        foreach (var target in all)
        {
            if (mode != AutoAssignMode.KeepKeys || PinnedSlot(project, target) is not { } slot) continue;
            if (taken[slot])
            {
                report.Notes.Add($"{NameOf(project, target)}: its Key's octave is already used by another zone/group, so it was moved.");
                continue;
            }
            taken[slot] = true;
            slotOf[target] = slot;
        }

        int cursor = 0;
        foreach (var cluster in clusters)
        {
            bool aligned = false;
            foreach (var target in cluster)
            {
                if (slotOf.ContainsKey(target)) continue;
                if (!aligned)
                {
                    cursor = (cursor + OctavesPerChannel - 1) / OctavesPerChannel * OctavesPerChannel;
                    aligned = true;
                }
                while (cursor < SlotCount && taken[cursor]) cursor++;
                int slot = cursor < SlotCount ? cursor : Array.IndexOf(taken, false);
                if (slot < 0)
                {
                    slot = SlotCount - 1;
                    report.Notes.Add($"{NameOf(project, target)}: no free octave left; it shares the last one.");
                }
                taken[slot] = true;
                slotOf[target] = slot;
            }
        }

        project.Mappings.RemoveAll(m => m.Id.StartsWith("macro:", StringComparison.Ordinal));
        foreach (var target in all)
        {
            int slot = slotOf[target];
            int channel = slot / OctavesPerChannel;
            int baseNote = slot % OctavesPerChannel * NotesPerOctave;
            project.Mappings.AddRange(DefaultMacros.For(target, channel, baseNote));

            bool hasKey = false;
            foreach (var m in project.Mappings)
            {
                if (m.Target != target || m.Id.StartsWith("macro:", StringComparison.Ordinal) || m.Mode is not (MappingMode.Trigger or MappingMode.Gate)) continue;
                hasKey = true;
                if (m.Source.Kind != SourceKind.MidiNote) continue;
                var root = SourceAddress.Note(baseNote + DefaultMacros.KeyOffset, channel);
                if (m.Source.Channel == SourceAddress.Any)
                    report.Notes.Add($"{NameOf(project, target)}: Key {m.Source} was any-channel; pinned to {root}.");
                m.Source = root;
            }

            if (!hasKey)
            {
                project.Mappings.Add(new Mapping
                {
                    Id = $"key-{Guid.NewGuid():N}",
                    Source = SourceAddress.Note(baseNote + DefaultMacros.KeyOffset, channel),
                    Target = target,
                    Param = ParamId.EffectIntensity,
                    Mode = MappingMode.Gate,
                    EffectId = EffectSeeder.Suggest(project, target),
                    Transform = Transform.Identity,
                });
            }
        }

        return report;
    }

    /// <summary>The slot a target's existing Key already sits on, if that Key is a plain note on an explicit
    /// channel and on an octave root - the only kind that can be honoured as-is.</summary>
    private static int? PinnedSlot(Project project, TargetRef target)
    {
        foreach (var m in project.Mappings)
        {
            if (m.Target != target || m.Id.StartsWith("macro:", StringComparison.Ordinal)) continue;
            if (m.Mode is not (MappingMode.Trigger or MappingMode.Gate) || m.Source.Kind != SourceKind.MidiNote) continue;
            var s = m.Source;
            if (s.Channel is < 0 or >= ChannelCount) continue;
            if (s.Number % NotesPerOctave != 0 || s.Number / NotesPerOctave >= OctavesPerChannel) continue;
            return s.Channel * OctavesPerChannel + s.Number / NotesPerOctave;
        }
        return null;
    }

    /// <summary>Same-named zones that sit in no group at all (a device SignalRGB reports as several parts, say)
    /// get one group of that name, or join an existing group of that name.</summary>
    private static void GroupSameNamedZones(Project project, AutoAssignReport report)
    {
        var sets = project.Zones.Where(z => z.GroupIds.Count == 0)
            .GroupBy(z => z.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Count() >= 2);
        foreach (var set in sets)
        {
            var group = project.Groups.FirstOrDefault(g => string.Equals(g.Name, set.Key, StringComparison.OrdinalIgnoreCase));
            if (group is null)
            {
                group = new Group { Id = Guid.NewGuid().ToString("N")[..8], Name = set.Key };
                project.Groups.Add(group);
            }
            foreach (var z in set) z.GroupIds.Add(group.Id);
            report.Notes.Add($"Grouped {set.Count()} zones named \"{set.Key}\" into group \"{group.Name}\".");
        }
    }

    private static List<List<TargetRef>> BuildClusters(Project project)
    {
        var members = project.Groups.ToDictionary(g => g.Id,
            g => project.Zones.Where(z => z.GroupIds.Contains(g.Id)).Select(z => z.Id).ToHashSet());
        var index = project.Groups.Select((g, i) => (g.Id, i)).ToDictionary(t => t.Id, t => t.i);

        string? ParentOf(Group g)
        {
            var mine = members[g.Id];
            if (mine.Count == 0) return null;
            return project.Groups
                .Where(h => h.Id != g.Id)
                .Select(h => (h, set: members[h.Id]))
                .Where(t => t.set.IsSupersetOf(mine) && (t.set.Count > mine.Count || index[t.h.Id] < index[g.Id]))
                .OrderBy(t => t.set.Count).ThenBy(t => index[t.h.Id])
                .Select(t => t.h.Id)
                .FirstOrDefault();
        }

        var parent = project.Groups.ToDictionary(g => g.Id, g => ParentOf(g));
        string RootOf(string id)
        {
            var seen = new HashSet<string>();
            while (parent[id] is { } p && seen.Add(id)) id = p;
            return id;
        }

        var children = project.Groups.GroupBy(g => parent[g.Id] ?? "")
            .ToDictionary(g => g.Key, g => g.OrderBy(x => index[x.Id]).Select(x => x.Id).ToList());

        var owner = new Dictionary<string, string>();
        foreach (var z in project.Zones)
        {
            var best = z.GroupIds.Where(members.ContainsKey).OrderBy(id => members[id].Count).ThenBy(id => index[id]).FirstOrDefault();
            if (best is not null) owner[z.Id] = best;
        }

        var clusters = new List<List<TargetRef>>();
        foreach (var rootId in children.GetValueOrDefault("") ?? new List<string>())
        {
            var order = new List<string>();
            void Walk(string id)
            {
                order.Add(id);
                foreach (var c in children.GetValueOrDefault(id) ?? new List<string>()) Walk(c);
            }
            Walk(rootId);

            var cluster = order.Select(TargetRef.Group).ToList();
            foreach (var gid in order)
            {
                var zones = project.Zones.Where(z => owner.TryGetValue(z.Id, out var o) && o == gid && RootOf(o) == rootId);
                cluster.AddRange(zones.OrderBy(ZoneKey).Select(z => TargetRef.Zone(z.Id)));
            }
            clusters.Add(cluster);
        }

        var loose = project.Zones.Where(z => !owner.ContainsKey(z.Id)).OrderBy(ZoneKey).Select(z => TargetRef.Zone(z.Id)).ToList();
        if (loose.Count > 0) clusters.Add(loose);
        return clusters;
    }

    private static (int Rank, int Number, float X, float Y) ZoneKey(Zone z)
    {
        int rank = 9, number = 0;
        foreach (Match m in Regex.Matches(z.Name.ToLowerInvariant(), "[a-z]+|[0-9]+"))
        {
            if (char.IsDigit(m.Value[0])) number = int.TryParse(m.Value, out var n) ? n : 0;
            else if (PositionRank.TryGetValue(m.Value, out var r)) rank = r;
        }
        return (rank, number, z.Rect.X, z.Rect.Y);
    }

    private static string NameOf(Project project, TargetRef target) =>
        (target.Kind == TargetKind.Zone ? project.FindZone(target.Id)?.Name : project.FindGroup(target.Id)?.Name) ?? target.Id;
}
