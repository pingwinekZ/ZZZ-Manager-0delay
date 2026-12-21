using System.Text.Json.Serialization;

namespace ZZZManager.Core;

/// <summary>
/// Wire DTOs for the website's local HTTP API. Field names mirror
/// <c>app/src/discManager/types.ts</c> in the zenless-optimizer repo.
/// </summary>
public sealed class DiscSubstatDto
{
    /// <summary>Substat key, e.g. <c>crit_dmg_</c>.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Number of rolls on this substat (base roll included). Compared for exact equality when given.</summary>
    public int? Upgrades { get; set; }

    /// <summary>Optional displayed value (fractions for percentages). Checked with a +/-0.15 tolerance when given.</summary>
    public double? Value { get; set; }
}

public sealed class DiscDto
{
    /// <summary>Correlation id, unique per job, echoed back in <c>results[].id</c>.</summary>
    public string? Id { get; set; }

    public string SetKey { get; set; } = string.Empty;
    public string SlotKey { get; set; } = string.Empty;
    public string Rarity { get; set; } = string.Empty;
    public int Level { get; set; }
    public string MainStatKey { get; set; } = string.Empty;
    public List<DiscSubstatDto>? Substats { get; set; }

    /// <summary>Owner character key; empty/absent means unequipped.</summary>
    public string? Location { get; set; }

    public bool? Lock { get; set; }
}

public sealed class LockRequest
{
    public List<DiscDto>? Lock { get; set; }
    public List<DiscDto>? Unlock { get; set; }
}

public sealed class DismantleRequest
{
    public List<DiscDto>? Dismantle { get; set; }

    /// <summary>Optional extra list accepted by the manager for clearing a discard mark (the site never sends it).</summary>
    public List<DiscDto>? Unmark { get; set; }
}

public sealed class EquipInstruction
{
    public DiscDto? Disc { get; set; }

    /// <summary>Target agent key, or empty to unequip.</summary>
    public string? Location { get; set; }
}

public sealed class EquipRequest
{
    public List<EquipInstruction>? Equip { get; set; }
}

public sealed class ErrorResponse
{
    public string Error { get; set; } = string.Empty;

    public ErrorResponse()
    {
    }

    public ErrorResponse(string error)
    {
        Error = error;
    }
}
