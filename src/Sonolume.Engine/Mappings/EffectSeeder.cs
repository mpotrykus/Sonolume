using System.Linq;
using Sonolume.Engine.Effects;
using Sonolume.Engine.Model;

namespace Sonolume.Engine.Mappings;

/// <summary>Picks the effect a freshly created Key mapping should start with: whatever the target's group-mates
/// already use (the user's own convention), else a guess from the target's name, else solid.</summary>
public static class EffectSeeder
{
    private static readonly (string[] Keywords, string Effect)[] NameHints =
    {
        (new[] { "kick", "bass", "tom" }, PulseEffect.TypeName),
        (new[] { "snare", "clap", "rim", "hat", "cymbal", "crash", "ride" }, FlashEffect.TypeName),
    };

    public static string Suggest(Project project, TargetRef target)
    {
        var fromMates = FromMates(project, target);
        if (fromMates is not null) return fromMates;

        string name = new string((target.Kind == TargetKind.Zone ? project.FindZone(target.Id)?.Name : project.FindGroup(target.Id)?.Name ?? "")
            ?.ToLowerInvariant().Where(char.IsLetter).ToArray() ?? Array.Empty<char>());
        foreach (var (keywords, effect) in NameHints)
            if (keywords.Any(name.Contains)) return effect;
        return SolidEffect.TypeName;
    }

    private static string? FromMates(Project project, TargetRef target)
    {
        IEnumerable<string> mateZoneIds;
        if (target.Kind == TargetKind.Zone)
        {
            var zone = project.FindZone(target.Id);
            if (zone is null || zone.GroupIds.Count == 0) return null;
            mateZoneIds = project.Zones.Where(z => z.Id != zone.Id && z.GroupIds.Intersect(zone.GroupIds).Any()).Select(z => z.Id);
        }
        else
        {
            mateZoneIds = project.Zones.Where(z => z.GroupIds.Contains(target.Id)).Select(z => z.Id);
        }

        var ids = mateZoneIds.ToHashSet();
        var effects = project.Mappings
            .Where(m => m.Mode is MappingMode.Trigger or MappingMode.Gate && m.EffectId is not null
                        && m.Target.Kind == TargetKind.Zone && ids.Contains(m.Target.Id))
            .Select(m => m.EffectId!)
            .ToList();
        if (effects.Count == 0) return null;
        return effects.GroupBy(e => e).OrderByDescending(g => g.Count()).First().Key;
    }
}
