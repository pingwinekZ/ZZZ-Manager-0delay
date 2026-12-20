namespace ZZZManager.Calibration;

public sealed record CalibrationShot(string Id, string Title, string Group, bool Required, string Instructions);

/// <summary>
/// The 1920×1080 English screenshot set needed to calibrate the layout profile, OCR regions and
/// key hints before any input is sent to the live game (see PLAN.md, M0 and section 6).
/// </summary>
public static class CalibrationChecklist
{
    public const string WarehouseGroup = "Warehouse (Drive Disc storage)";
    public const string KeysGroup = "Key hints";
    public const string AgentGroup = "Agent equipment";
    public const string ExtraGroup = "Optional extras";

    public static readonly IReadOnlyList<CalibrationShot> Shots =
    [
        new("warehouse_selected_unlocked",
            "Storage + selected disc (unlocked, not discarded)",
            WarehouseGroup,
            Required: true,
            "In the English game client at 1920×1080, open the Drive Discs storage (B → Drive Discs tab) " +
            "and select a disc that is NOT locked and NOT marked as discarded, so its detail panel, lock " +
            "icon and discard icon are all clearly visible. Keep the detail panel fully on screen."),
        new("warehouse_selected_locked",
            "Storage + selected disc (locked)",
            WarehouseGroup,
            Required: true,
            "Same storage screen, with a disc selected that is LOCKED (locked icon visible on the tile and " +
            "in the detail panel). Not marked as discarded."),
        new("warehouse_selected_discarded",
            "Storage + selected disc (marked as discarded)",
            WarehouseGroup,
            Required: true,
            "Same storage screen, with an UNLOCKED disc selected that is marked as discarded (discard mark " +
            "visible on the tile and/or in the detail panel)."),
        new("warehouse_selected_locked_discarded",
            "Storage + selected disc (locked AND discarded)",
            WarehouseGroup,
            Required: false,
            "Optional: only if the game allows a disc to be locked and marked as discarded at the same time. " +
            "Capture the resulting icon combination."),
        new("warehouse_top_count",
            "Storage scrolled to the top (inventory count visible)",
            WarehouseGroup,
            Required: false,
            "Optional: storage scrolled all the way to the top so the title and the inventory count " +
            "(current / capacity) are visible."),
        new("lock_key_hint",
            "Lock key hint",
            KeysGroup,
            Required: true,
            "With an unlocked disc selected, capture the screen where the Lock key hint is shown " +
            "(the button prompt in the detail panel / footer, including its key cap). Do not press the key."),
        new("discard_key_hint",
            "Discard key hint",
            KeysGroup,
            Required: true,
            "With an unlocked, not-yet-discarded disc selected, capture the screen where the Discard key " +
            "hint is shown (the button prompt including its key cap). Do not press the key."),
        new("agent_equipment_screen",
            "Agent equipment screen (header name + selected disc)",
            AgentGroup,
            Required: true,
            "Open an agent's Details → Equipment → Drive Disc slot list, with one disc selected so the " +
            "agent name header, the slot list and the selected disc's preview/detail are all visible. " +
            "Use an agent whose English name has two words if possible (for example 'Zhu Yuan' or 'Soldier 11')."),
        new("agent_bar",
            "Agent screen with the agent name in the header/bar",
            AgentGroup,
            Required: true,
            "Capture the character/agent screen where the agent's name is shown in the header or agent bar " +
            "(the view you cycle with the left/right arrows)."),
        new("agent_slot_list",
            "Slot disc list opened (with set filter if available)",
            ExtraGroup,
            Required: false,
            "Optional: an agent's Drive Disc slot list opened from Equipment, showing the disc tiles and any " +
            "filter controls."),
        new("equip_replace_button",
            "Equip / Replace button",
            ExtraGroup,
            Required: false,
            "Optional: the slot list with a disc selected so the Equip or Replace button is visible."),
        new("owner_switch_prompt",
            "Owner-switch prompt ('currently equipped by …')",
            ExtraGroup,
            Required: false,
            "Optional: the confirmation prompt shown when equipping a disc that another agent currently wears. " +
            "Do not confirm the swap."),
    ];

    public static CalibrationShot? Find(string id) =>
        Shots.FirstOrDefault(shot => string.Equals(shot.Id, id, StringComparison.OrdinalIgnoreCase));

    public static int RequiredCount => Shots.Count(shot => shot.Required);
}
