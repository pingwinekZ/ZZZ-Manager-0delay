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
        new("agent_name_header_multi",
            "Agent name headers for 3-5 distinct agents (Base Stats tab)",
            AgentGroup,
            Required: true,
            "Capture the Details → Base Stats screen for at least 3-5 different agents, including one with a single-word " +
            "name and one with a two-word name (e.g. 'Robin', 'Zhu Yuan', 'Soldier 11'), so agent-name OCR templates " +
            "cover the full range. Agent bar must be visible at the top."),
        new("agent_bar_left_end",
            "Agent bar scrolled to the left end",
            AgentGroup,
            Required: true,
            "On the Details screen, scroll/cycle the agent bar all the way left so the first agent is selected and the " +
            "left arrow is disabled/absent. Capture the header area."),
        new("agent_bar_right_end",
            "Agent bar scrolled to the right end",
            AgentGroup,
            Required: true,
            "Cycle the agent bar all the way right so the last agent is selected and the right arrow is disabled/absent. " +
            "Capture the header area."),
        new("equipment_slot_occupied",
            "Equipment tab with one occupied slot selected",
            AgentGroup,
            Required: true,
            "Equipment tab with a disc equipped in at least one slot and that slot selected, so the selected-disc preview " +
            "panel shows a one-line title (e.g. 'Yunkui Tales [ 1 ]')."),
        new("equipment_slot_wrapped_title",
            "Selected disc preview with a wrapped two-line title",
            AgentGroup,
            Required: true,
            "Select a disc whose name wraps onto two lines (e.g. 'Bunny in Wonderland' / '[ 1 ]') so the preview panel " +
            "shows the title on two lines and the level pill + stat rows are shifted down."),
        new("equipment_disc_grid_top",
            "Equipment disc grid scrolled to top (scrollbar visible)",
            AgentGroup,
            Required: true,
            "Open a slot's disc list and scroll to the very top; capture the left 4x5 disc grid with the vertical " +
            "scrollbar at the left edge (top/bottom arrows visible)."),
        new("equipment_disc_grid_bottom",
            "Equipment disc grid scrolled to bottom (scrollbar visible)",
            AgentGroup,
            Required: true,
            "Scroll the same slot list to the very bottom and capture it, so scrollbar thumb position at both extremes " +
            "is calibrated."),
        new("equipment_disc_grid_middle",
            "Equipment disc grid mid-scroll (scrollbar visible)",
            AgentGroup,
            Required: false,
            "Scroll the slot list to a middle position and capture it, for validating thumb displacement per wheel notch."),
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
