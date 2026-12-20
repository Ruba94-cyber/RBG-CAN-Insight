namespace RbgCanInsight.DiagData;

public enum LayerConflictKind { DidDefinition, DtcDefinition, RoutineDefinition }

/// <summary>Two layers define the same identifier differently; the higher-priority layer won.</summary>
public sealed record LayerConflict(
    LayerConflictKind Kind, int Identifier, string Winner, string Loser, string Detail);

public sealed record LayeredCatalog(DidCatalog Catalog, IReadOnlyList<LayerConflict> Conflicts);

/// <summary>
/// Combines several catalogs of the same ECU (for example a CDD base plus an ODX override) by priority.
/// Entries absent from a higher layer fall through; entries defined by several layers take the highest-priority
/// definition and are listed as conflicts when the layers disagree about names or field layouts.
/// </summary>
public static class CatalogLayering
{
    /// <param name="layers">Highest priority first.</param>
    public static LayeredCatalog Layer(IReadOnlyList<DidCatalog> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        if (layers.Count == 0) throw new ArgumentException("At least one catalog is required.", nameof(layers));
        var conflicts = new List<LayerConflict>();
        var dids = new Dictionary<int, (DidParameter Value, DidCatalog Owner)>();
        var dtcs = new Dictionary<int, (DiagnosticTroubleCode Value, DidCatalog Owner)>();
        var routines = new Dictionary<int, (DiagnosticRoutine Value, DidCatalog Owner)>();

        foreach (var layer in layers)
        {
            foreach (var did in layer.Parameters)
            {
                if (!dids.TryGetValue(did.Did, out var existing)) dids[did.Did] = (did, layer);
                else if (DidDiffers(existing.Value, did, out var detail))
                    conflicts.Add(new LayerConflict(LayerConflictKind.DidDefinition, did.Did, existing.Owner.Name, layer.Name, detail));
            }
            foreach (var dtc in layer.DtcDefinitions)
            {
                if (!dtcs.TryGetValue(dtc.Code, out var existing)) dtcs[dtc.Code] = (dtc, layer);
                else if (!string.Equals(existing.Value.DisplayName, dtc.DisplayName, StringComparison.Ordinal))
                    conflicts.Add(new LayerConflict(LayerConflictKind.DtcDefinition, dtc.Code, existing.Owner.Name, layer.Name,
                        $"Name '{existing.Value.DisplayName}' vs '{dtc.DisplayName}'."));
            }
            foreach (var routine in layer.RoutineDefinitions)
            {
                if (!routines.TryGetValue(routine.Identifier, out var existing)) routines[routine.Identifier] = (routine, layer);
                else if (!string.Equals(existing.Value.DisplayName, routine.DisplayName, StringComparison.Ordinal))
                    conflicts.Add(new LayerConflict(LayerConflictKind.RoutineDefinition, routine.Identifier, existing.Owner.Name,
                        layer.Name, $"Name '{existing.Value.DisplayName}' vs '{routine.DisplayName}'."));
            }
        }

        var top = layers[0];
        var merged = top with
        {
            Name = string.Join(" + ", layers.Select(l => l.Name)),
            Parameters = dids.Values.Select(v => v.Value).OrderBy(d => d.Did).ToArray(),
            TroubleCodes = dtcs.Values.Select(v => v.Value).OrderBy(d => d.Code).ToArray(),
            Routines = routines.Values.Select(v => v.Value).OrderBy(r => r.Identifier).ToArray(),
            Services = layers.SelectMany(l => l.ServiceDefinitions)
                .DistinctBy(s => (s.ServiceId, s.SubFunction, s.Identifier)).ToArray(),
            Connections = layers.SelectMany(l => l.ConnectionDefinitions).Take(1).ToArray()
        };
        return new LayeredCatalog(merged, conflicts);
    }

    private static bool DidDiffers(DidParameter winner, DidParameter loser, out string detail)
    {
        var parts = new List<string>();
        if (!string.Equals(winner.DisplayName, loser.DisplayName, StringComparison.Ordinal))
            parts.Add($"name '{winner.DisplayName}' vs '{loser.DisplayName}'");
        if (winner.Fields.Count != loser.Fields.Count ||
            winner.Fields.Zip(loser.Fields).Any(p =>
                p.First.BitOffset != p.Second.BitOffset || p.First.BitLength != p.Second.BitLength ||
                p.First.Factor != p.Second.Factor || p.First.Offset != p.Second.Offset || p.First.Unit != p.Second.Unit))
            parts.Add($"field layout ({winner.Fields.Count} vs {loser.Fields.Count} field(s) or differing positions/scaling)");
        detail = string.Join("; ", parts);
        return parts.Count > 0;
    }
}
