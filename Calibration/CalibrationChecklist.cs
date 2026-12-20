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
    public const string AgentGroup = "Agent details";
    public const string ExtraGroup = "Optional extras";

    public static readonly IReadOnlyList<CalibrationShot> Shots =
    [
        new("warehouse_selected_unlocked",
            "Storage + selected disc (unlocked, not discarded)",
            WarehouseGroup,
            Required: true,
            "Open the Drive Disc Storage screen and select a disc that is NOT locked and NOT marked as discarded, " +
            "so the detail panel, the lock / discard icons and the bottom-right key hints ('R Discard', 'T Lock') " +
            "are all clearly visible."),
        new("warehouse_selected_locked",
            "Storage + selected disc (locked)",
            WarehouseGroup,
            Required: true,
            "Same storage screen, with a LOCKED disc selected (lock badge on the tile, bottom-right hint shows " +
            "'T Unlock'). Not marked as discarded."),
        new("warehouse_selected_discarded",
            "Storage + selected disc (marked as discarded)",
            WarehouseGroup,
            Required: true,
            "Same storage screen, with an UNLOCKED disc selected that is marked as discarded (discard badge on the " +
            "tile, bottom-right hint shows 'R Remove Discard'). Note: a disc cannot be locked and discarded at the " +
            "same time — locking a discarded disc clears the discard mark, and discarding a locked disc asks for " +
            "confirmation (capture that popup as 'discard_locked_confirm' instead)."),
        new("warehouse_top_count",
            "Storage scrolled to the top (title + inventory count visible)",
            WarehouseGroup,
            Required: false,
            "Storage scrolled all the way to the top so the header 'Drive Disc Storage [ current / capacity ]' and " +
            "the inventory count are fully visible."),
        new("discard_locked_confirm",
            "Confirm discarding a locked disc (popup)",
            WarehouseGroup,
            Required: false,
            "Select a LOCKED disc and press R (Discard). The popup 'This Drive Disc is locked. Switch it to " +
            "discarded status?' with Cancel / Confirm appears. Capture the popup and choose Cancel so the disc " +
            "stays locked."),
        new("lock_key_hint",
            "Lock key hint ('T Lock' / 'T Unlock')",
            KeysGroup,
            Required: true,
            "The key hints are at the bottom-right of the Drive Disc Storage screen: T toggles Lock / Unlock and R " +
            "toggles Discard / Remove Discard. With an unlocked disc selected, capture the screen showing the " +
            "'T Lock' hint. Do not press the key."),
        new("discard_key_hint",
            "Discard key hint ('R Discard' / 'R Remove Discard')",
            KeysGroup,
            Required: true,
            "With an unlocked disc selected that is NOT marked as discarded, capture the screen showing the " +
            "'R Discard' hint at the bottom-right. Do not press the key."),
        new("agent_name_header",
            "Agent name header (Details → Base Stats / Character screen)",
            AgentGroup,
            Required: true,
            "The agent's name is NOT shown on the Equipment tab. Open the agent's Details screen on the Base Stats " +
            "tab: the name is shown in the AGENT INFO header (and in the agent bar at the top). Use an agent whose " +
            "English name has two words if possible (for example 'Zhu Yuan' or 'Soldier 11')."),
        new("agent_equipment_screen",
            "Agent Equipment tab (disc loadout + selected disc)",
            AgentGroup,
            Required: true,
            "Open the same agent's Details → Equipment tab. The agent name is not shown here: capture the Drive " +
            "Disc loadout slots on the right with a disc selected so the selected disc and its detail preview are " +
            "visible. If a disc slot's list is opened, capture that as 'agent_slot_list' too."),
        new("agent_slot_list",
            "Slot disc list opened (Filter / Compare / Recommend / Dismantle)",
            AgentGroup,
            Required: false,
            "Open a disc slot from the Equipment tab so its disc list is shown (Filter button at top-left; " +
            "Compare / Recommend / Unequip All / Enhance / Equip or Replace at the bottom)."),
        new("equip_replace_button",
            "Equip / Replace button",
            ExtraGroup,
            Required: false,
            "The slot disc list with a disc selected so the Equip or Replace button is visible next to the agent's " +
            "disc loadout. Do not confirm a swap."),
        new("owner_switch_prompt",
            "Owner-switch prompt ('currently equipped by …')",
            ExtraGroup,
            Required: false,
            "The confirmation prompt shown when equipping a disc that another agent currently wears " +
            "('<Disc> [n] is currently equipped by <Agent>. Switch?'). Capture it and choose Cancel so nothing " +
            "changes."),
    ];

    public static CalibrationShot? Find(string id) =>
        Shots.FirstOrDefault(shot => string.Equals(shot.Id, id, StringComparison.OrdinalIgnoreCase));

    public static int RequiredCount => Shots.Count(shot => shot.Required);
}
