using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZZZManager.Core;

/// <summary>One substat in a ZOD snapshot (the capture app always writes four slots, padding with empty keys).</summary>
public sealed class ZodSubstat
{
    public string Key { get; set; } = string.Empty;
    public int Upgrades { get; set; }
}

/// <summary>One drive disc in a ZOD snapshot (keys match <c>zzz-export/src/zod.rs</c>).</summary>
public sealed class ZodDisc
{
    public string SetKey { get; set; } = string.Empty;
    public string SlotKey { get; set; } = string.Empty;
    public int Level { get; set; }
    public string Rarity { get; set; } = string.Empty;
    public string MainStatKey { get; set; } = string.Empty;
    public string? Location { get; set; }
    public bool Lock { get; set; }

    [JsonPropertyName("trash")]
    public bool Trash { get; set; }

    public List<ZodSubstat>? Substats { get; set; }
    public int? Uid { get; set; }
}

public sealed class ZodCharacter
{
    public string Key { get; set; } = string.Empty;
    public int Level { get; set; }
    public string? WengineKey { get; set; }
}

public sealed class ZodWengine
{
    public string Key { get; set; } = string.Empty;
    public int Level { get; set; }
    public string? Location { get; set; }
}

/// <summary>
/// Captured material balances carried by the live feed (<c>materials</c> in
/// <c>zzz-export/src/zod.rs</c>). Each key is null when the capture has not seen that item yet.
/// </summary>
public sealed class ZodMaterials
{
    public long? Dennies { get; set; }
    public long? MoldedPlatingAgent { get; set; }
    public long? CrystallizedPlatingAgent { get; set; }
    public long? EtherPlatingAgent { get; set; }
    public long? HifiMasterCopy { get; set; }

    /// <summary>
    /// The owned balance of the Enhance menu EXP material at <paramref name="index"/> (left to
    /// right: Molded, Crystallized and Ether Plating Agent), or null when not captured.
    /// </summary>
    public long? DriveDiscExpOwned(int index) => index switch
    {
        0 => MoldedPlatingAgent,
        1 => CrystallizedPlatingAgent,
        2 => EtherPlatingAgent,
        _ => null,
    };
}

/// <summary>
/// A ZOD snapshot as broadcast over the live feed (<c>ws://127.0.0.1:23313/ws</c>).
/// A category is null when the capture app has no data for it (it is left untouched by the site).
/// </summary>
public sealed class ZodSnapshot
{
    public string Format { get; set; } = string.Empty;
    public int Version { get; set; }
    public string? Source { get; set; }
    public long? ExportDate { get; set; }
    public List<ZodCharacter>? Characters { get; set; }
    public List<ZodDisc>? Discs { get; set; }
    public List<ZodWengine>? Wengines { get; set; }
    public ZodMaterials? Materials { get; set; }
    public int? PlayerUid { get; set; }

    public static ZodSnapshot? Parse(string json)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<ZodSnapshot>(json, JsonDefaults.Read);
            if (snapshot is null || !string.Equals(snapshot.Format, "ZOD", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return snapshot;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Converts the ZOD discs into website DTOs (no correlation ids; used for context only).</summary>
    public IReadOnlyList<DiscDto> ToDiscDtos()
    {
        if (Discs is null || Discs.Count == 0)
        {
            return Array.Empty<DiscDto>();
        }

        var result = new List<DiscDto>(Discs.Count);
        for (var index = 0; index < Discs.Count; index++)
        {
            var disc = Discs[index];
            var substats = new List<DiscSubstatDto>();
            if (disc.Substats is not null)
            {
                foreach (var substat in disc.Substats)
                {
                    if (string.IsNullOrWhiteSpace(substat.Key) || substat.Upgrades <= 0)
                    {
                        continue;
                    }

                    substats.Add(new DiscSubstatDto { Key = substat.Key, Upgrades = substat.Upgrades });
                }
            }

            result.Add(new DiscDto
            {
                Id = disc.Uid is { } uid ? $"zod-{uid}" : $"zod-{index}",
                SetKey = disc.SetKey,
                SlotKey = disc.SlotKey,
                Rarity = disc.Rarity,
                Level = disc.Level,
                MainStatKey = disc.MainStatKey,
                Substats = substats,
                Location = disc.Location ?? string.Empty,
                Lock = disc.Lock,
            });
        }

        return result;
    }
}

/// <summary>
/// In-app context built from the latest ZOD live feed snapshot. Used for the test picker and for
/// cross-checking on-screen scans; never used instead of on-screen verification.
/// </summary>
public sealed class ZodInventoryContext
{
    public IReadOnlyList<DiscDto> Discs { get; }
    public DateTime? UpdatedAt { get; }
    public string? PlayerUid { get; }
    public ZodMaterials? Materials { get; }

    private ZodInventoryContext(
        IReadOnlyList<DiscDto> discs,
        DateTime? updatedAt,
        string? playerUid,
        ZodMaterials? materials = null)
    {
        Discs = discs;
        UpdatedAt = updatedAt;
        PlayerUid = playerUid;
        Materials = materials;
    }

    public static ZodInventoryContext Empty { get; } = new(Array.Empty<DiscDto>(), null, null);

    public static ZodInventoryContext FromSnapshot(ZodSnapshot snapshot, DateTime? receivedAt = null)
    {
        return new ZodInventoryContext(
            snapshot.ToDiscDtos(),
            receivedAt ?? DateTime.Now,
            snapshot.PlayerUid?.ToString(),
            snapshot.Materials);
    }

    public int CountBySet(string setKey)
    {
        var count = 0;
        foreach (var disc in Discs)
        {
            if (string.Equals(disc.SetKey, setKey, StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    public int CountLocked()
    {
        var count = 0;
        foreach (var disc in Discs)
        {
            if (disc.Lock == true)
            {
                count++;
            }
        }

        return count;
    }

    public int CountTrashed()
    {
        // The DTO does not carry the trash flag; kept for symmetry with future feed context.
        return 0;
    }
}
