using CkCommons;
using CkCommons.Gui;
using CkCommons.Raii;
using CkCommons.Textures;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using GagSpeak.CustomCombos.Padlock;
using GagSpeak.CustomCombos.Pairs;
using GagSpeak.Kinksters;
using GagSpeak.PlayerClient;
using GagSpeak.Services;
using GagSpeak.Services.Mediator;
using GagSpeak.Services.Textures;
using GagSpeak.Services.Tutorial;
using GagSpeak.Utils;
using GagSpeak.WebAPI;
using GagspeakAPI.Attributes;
using GagspeakAPI.Data;
using GagspeakAPI.Extensions;
using GagspeakAPI.Hub;
using GagspeakAPI.Network;
using GagspeakAPI.Reporting;
using GagspeakAPI.Util;
using OtterGui;
using OtterGui.Text;
using Penumbra.GameData.Enums;
using Penumbra.GameData.Structs;

namespace GagSpeak.Gui.MainWindow;

public sealed class KinksterInteractionsUI : WindowMediatorSubscriberBase
{
    private enum SlotAction : byte
    {
        None = 0,
        Apply = 1,
        Lock = 2,
        Unlock = 3,
        Remove = 4,
    }

    private enum SlotOccupantKind : byte
    {
        Empty = 0,
        RestraintSet = 1,
        RestraintLayer = 2,
        Restriction = 3,
        Gag = 4,
    }

    private readonly record struct SlotOccupancy(
        SlotOccupantKind Kind,
        string DisplayText,
        EquipItem IconItem,
        string Tooltip);

    // Intuitive FFXIV paperdoll ordering: left = body gear (top-to-bottom), right = accessories (top-to-bottom).
    private static readonly EquipSlot[] BodySlots =
    [
        EquipSlot.Head,
        EquipSlot.Body,
        EquipSlot.Hands,
        EquipSlot.Legs,
        EquipSlot.Feet,
    ];

    private static readonly EquipSlot[] AccessorySlots =
    [
        EquipSlot.Ears,
        EquipSlot.Neck,
        EquipSlot.Wrists,
        EquipSlot.LFinger,
        EquipSlot.RFinger,
    ];

    private readonly MainHub _hub;
    private readonly SidePanelPair _sidePanelPair;
    private readonly TextureService _textures;
    private readonly KinksterInfoCache _cache;

    // Independent per-slot combos & state so all 3 gag slots and all 5 restriction slots operate simultaneously.
    private readonly PairGagCombo[] _gagCombos = new PairGagCombo[Constants.MaxGagSlots];
    private readonly PairGagPadlockCombo[] _gagLocks = new PairGagPadlockCombo[Constants.MaxGagSlots];
    private readonly SlotAction[] _gagOpenActions = new SlotAction[Constants.MaxGagSlots];

    private readonly PairRestrictionCombo[] _restrictionCombos = new PairRestrictionCombo[Constants.MaxRestrictionSlots];
    private readonly PairRestrictionPadlockCombo[] _restrictionLocks = new PairRestrictionPadlockCombo[Constants.MaxRestrictionSlots];
    private readonly SlotAction[] _restrictionOpenActions = new SlotAction[Constants.MaxRestrictionSlots];

    private readonly PairRestraintCombo _restraintCombo;
    private readonly PairRestraintPadlockCombo _restraintLockCombo;
    private SlotAction _restraintOpenAction = SlotAction.None;

    // Layer toggle tracking for the active restraint set.
    private Guid _trackedRestraintId = Guid.Empty;
    private RestraintLayer _trackedActiveLayers = RestraintLayer.None;
    private RestraintLayer _addedLayers = RestraintLayer.None;
    private RestraintLayer _removedLayers = RestraintLayer.None;

    private readonly Dictionary<EquipSlot, SlotOccupancy> _slotOccupancies = new(10);
    private bool _removed;

    public Kinkster Kinkster { get; }

    public KinksterInteractionsUI(
        ILogger<KinksterInteractionsUI> logger,
        GagspeakMediator mediator,
        MainHub hub,
        SidePanelPair sidePanelPair,
        TextureService textures,
        HypnoEffectManager hypno,
        TutorialService guides,
        Kinkster kinkster)
        : base(logger, mediator, BuildWindowName(kinkster))
    {
        _hub = hub;
        _sidePanelPair = sidePanelPair;
        _textures = textures;
        Kinkster = kinkster;

        _cache = new KinksterInfoCache(logger, hub, kinkster, hypno, guides, $"KinksterEffectEditor_{kinkster.User.UID}");

        for (var i = 0; i < Constants.MaxGagSlots; i++)
        {
            var idx = i;
            _gagCombos[i] = new PairGagCombo(logger, hub, kinkster, () => _gagOpenActions[idx] = SlotAction.None);
            _gagLocks[i] = new PairGagPadlockCombo(logger, hub, kinkster, () => _gagOpenActions[idx] = SlotAction.None);
        }

        for (var i = 0; i < Constants.MaxRestrictionSlots; i++)
        {
            var idx = i;
            _restrictionCombos[i] = new PairRestrictionCombo(logger, hub, kinkster, () => _restrictionOpenActions[idx] = SlotAction.None);
            _restrictionLocks[i] = new PairRestrictionPadlockCombo(logger, hub, kinkster, () => _restrictionOpenActions[idx] = SlotAction.None);
        }

        _restraintCombo = new PairRestraintCombo(logger, hub, kinkster, () => _restraintOpenAction = SlotAction.None);
        _restraintLockCombo = new PairRestraintPadlockCombo(logger, hub, kinkster, () => _restraintOpenAction = SlotAction.None);

        Flags = WFlags.NoScrollbar | WFlags.NoScrollWithMouse;
        Size = new Vector2(1360, 700);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = true;

        this.PinningClickthroughFalse();
        this.SetBoundaries(new Vector2(1080, 560), ImGui.GetIO().DisplaySize);

        TitleBarButtons = new TitleBarButtonBuilder()
            .Add(FAI.User, $"Open {Kinkster.GetNickAliasOrUid()}'s Profile", () => Mediator.Publish(new OpenUserLightProfileMessage(Kinkster.User)))
            .Add(FAI.ExclamationTriangle, $"Report {Kinkster.GetNickAliasOrUid()}'s KinkPlate", () => Mediator.Publish(new OpenReportUIMessage(ReportKind.Profile, Kinkster.User, null, null)))
            .Build();

        Mediator.Subscribe<KinksterRemovedMessage>(this, msg =>
        {
            if (string.Equals(msg.UserData.UID, Kinkster.User.UID, StringComparison.Ordinal))
                CloseAndRemove();
        });

        Mediator.Subscribe<DisconnectedMessage>(this, _ => CloseAndRemove());
    }

    private static string BuildWindowName(Kinkster k)
        => $"Interactions with {k.GetNickAliasOrUid()}###KinksterInteractionsUI_{k.User.UID}";

    private void CloseAndRemove()
    {
        if (IsOpen)
            IsOpen = false;
        else
            PublishRemovalOnce();
    }

    private void PublishRemovalOnce()
    {
        if (_removed)
            return;
        _removed = true;
        Mediator.Publish(new RemoveCreatedWindowMessage(this));
    }

    public override void PreDraw()
    {
        WindowName = BuildWindowName(Kinkster);
        this.SetBoundaries(new Vector2(1080, 560), ImGui.GetIO().DisplaySize);
        base.PreDraw();
    }

    public override void OnClose()
    {
        PublishRemovalOnce();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _cache.Dispose();
        base.Dispose(disposing);
    }

    protected override void DrawInternal()
    {
        var dispName = Kinkster.GetNickAliasOrUid();

        if (!Kinkster.IsOnline)
        {
            CkGui.ColorTextCentered($"{dispName} is currently offline. Bondage and live interaction controls are disabled.", ImGuiColors.DalamudRed);
            ImGui.Separator();
        }

        UpdateSlotOccupancies();

        var avail = ImGui.GetContentRegionAvail();
        using var outerTable = ImRaii.Table("##PairInteractionsOuter_" + Kinkster.User.UID, 2,
                                            ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable |
                                            ImGuiTableFlags.SizingStretchProp, avail);
        if (!outerTable)
            return;

        ImGui.TableSetupColumn("BondageAndSlots", ImGuiTableColumnFlags.WidthStretch, 0.76f);
        ImGui.TableSetupColumn("Interactions", ImGuiTableColumnFlags.WidthStretch, 0.24f);
        ImGui.TableNextRow();

        // Left + Central combined area: top has Restraint & Layers | Slots | 3 Gag Slots; bottom spans all 5 Restriction Slots horizontally
        ImGui.TableNextColumn();
        DrawBondageAndSlotsArea(dispName, new Vector2(ImGui.GetContentRegionAvail().X, avail.Y));

        // Final column: Remaining interactions using existing logic
        ImGui.TableNextColumn();
        DrawRemainingInteractionsColumn(dispName, new Vector2(ImGui.GetContentRegionAvail().X, avail.Y));
    }

    private void DrawBondageAndSlotsArea(string dispName, Vector2 region)
    {
        using var area = CkRaii.Child("##BondageAndSlotsArea", region,
                                      wFlags: WFlags.NoScrollbar | WFlags.NoScrollWithMouse);
        var avail = ImGui.GetContentRegionAvail();
        var spacingY = ImGui.GetStyle().ItemSpacing.Y;

        var desiredBottomH = ComputeRestrictionPanelHeight();
        var bottomHeight = Math.Min(desiredBottomH, avail.Y * 0.46f);
        var topHeight = Math.Max(220f * ImGuiHelpers.GlobalScale, avail.Y - bottomHeight - spacingY);

        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(ImGui.GetStyle().CellPadding.X, 0f)))
        using (var topTable = ImRaii.Table("##BondageTopRow_" + Kinkster.User.UID, 3,
                                           ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable |
                                           ImGuiTableFlags.SizingStretchProp, new Vector2(avail.X, topHeight)))
        {
            if (topTable)
            {
                ImGui.TableSetupColumn("Restraint & Layers", ImGuiTableColumnFlags.WidthStretch, 0.28f);
                ImGui.TableSetupColumn("Equipment & Accessory Slots", ImGuiTableColumnFlags.WidthStretch, 0.41f);
                ImGui.TableSetupColumn("Gag Slots", ImGuiTableColumnFlags.WidthStretch, 0.31f);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                DrawRestraintAndLayersColumn(dispName, new Vector2(ImGui.GetContentRegionAvail().X, topHeight));

                ImGui.TableNextColumn();
                DrawIntuitiveSlotsView(new Vector2(ImGui.GetContentRegionAvail().X, topHeight));

                ImGui.TableNextColumn();
                DrawGagSlotsPanel(dispName, new Vector2(ImGui.GetContentRegionAvail().X, topHeight));
            }
        }

        // Spans horizontally below Restraint & Layers, Equipment & Accessory Slots, and Gag Slots
        DrawHorizontalRestrictionsPanel(dispName, new Vector2(avail.X, bottomHeight));
    }

    private float ComputeRestrictionPanelHeight()
    {
        var style = ImGui.GetStyle();
        var headerBarH = ImGui.GetFrameHeight() + 2f * ImGuiHelpers.GlobalScale;
        var baseRowsH = ImGui.GetTextLineHeightWithSpacing() * 3f + ImGui.GetFrameHeight();
        var extraH = style.ItemSpacing.Y + CkStyle.GetFrameRowsHeight(3);

        return MathF.Ceiling(headerBarH + style.WindowPadding.Y * 2f + style.CellPadding.Y * 2f + baseRowsH + extraH +
                             2f * ImGuiHelpers.GlobalScale);
    }

    #region Column 1: Restraint & Layers
    private void DrawRestraintAndLayersColumn(string dispName, Vector2 region)
    {
        using var container = CkRaii.HeaderChild("Restraint & Layers", region,
                                                 HeaderFlags.AlignCenter | HeaderFlags.SizeIncludesHeader);
        var width = ImGui.GetContentRegionAvail().X;

        using var onlineGuard = ImRaii.Disabled(!Kinkster.IsOnline);

        DrawRestraintControls(dispName, width);
        ImGui.Separator();
        DrawRestraintLayersControls(dispName, width);
    }

    private void DrawRestraintControls(string dispName, float width)
    {
        var k = Kinkster;
        var itemName = string.Empty;
        if (k.LightCache.Restraints.TryGetValue(k.ActiveRestraint.Identifier, out var activeItem))
            itemName = activeItem.Label;

        var hasItem = k.ActiveRestraint.Identifier != Guid.Empty;
        var hasPadlock = k.ActiveRestraint.Padlock is not Padlocks.None;

        var applyTxt = hasItem
            ? $"Applied Set: {(itemName.IsNullOrWhitespace() ? "Unknown Set" : itemName)}"
            : $"Apply a Restraint to {dispName}";
        var applyTT = $"Applies a Restraint to {dispName}.";
        var lockTxt = hasPadlock
            ? $"Locked with a {k.ActiveRestraint.Padlock.ToName()}"
            : hasItem ? $"Lock {dispName}'s Restraint Set" : "No Restraint Set to lock!";
        var lockTT = hasPadlock
            ? $"This Restraint Set is locked with a {k.ActiveRestraint.Padlock.ToName()}"
            : hasItem ? $"Locks the Restraint Set on {dispName}." : "No Restraint Set to lock!";
        var unlockTxt = hasPadlock ? $"Unlock {dispName}'s Restraint Set" : "No Padlock to unlock!";
        var unlockTT = hasPadlock ? $"Attempt to unlock {dispName}'s Restraint Set." : "No padlock is set!";
        var removeTxt = hasItem ? $"Remove {dispName}'s Restraint Set" : "Nothing to remove!";
        var removeTT = $"{removeTxt}.";

        ImGui.TextUnformatted("Restraint Set");

        // Apply / Swap Restraint
        if (CkGui.IconTextButton(FAI.Handcuffs, applyTxt, width, true, !k.PairPerms.ApplyRestraintSets || !k.ActiveRestraint.CanApply(), id: "##RestraintApplyBtn"))
            ToggleRestraintAction(SlotAction.Apply);
        CkGui.AttachTooltip(applyTT);

        if (_restraintOpenAction is SlotAction.Apply)
        {
            using (ImRaii.Child("##RestraintApplyChild", new Vector2(width, ImGui.GetFrameHeight())))
                _restraintCombo.DrawComboButton("##WinApplyRestraint", width, applyTT);
            ImGui.Separator();
        }

        // Lock Restraint
        var disableLock = !hasItem || hasPadlock || !k.PairPerms.LockRestraintSets;
        using (ImRaii.PushColor(ImGuiCol.Text, hasPadlock ? ImGuiColors.DalamudYellow : ImGuiColors.DalamudWhite))
        {
            if (CkGui.IconTextButton(FAI.Lock, lockTxt, width, true, disableLock, id: "##RestraintLockBtn"))
                ToggleRestraintAction(SlotAction.Lock);
        }
        CkGui.AttachTooltip(lockTT + (k.ActiveRestraint.Padlock.IsTimerLock() ? "--SEP----COL--" + k.ActiveRestraint.Timer.ToGsRemainingTimeFancy() : ""), color: ImGuiColors.ParsedPink);

        if (_restraintOpenAction is SlotAction.Lock)
        {
            using (ImRaii.Child("##RestraintLockChild", new Vector2(width, CkStyle.TwoRowHeight())))
                _restraintLockCombo.DrawLockCombo("##WinLockRestraint", width, 0, lockTxt, lockTT, true);
            ImGui.Separator();
        }

        // Unlock Restraint
        var disableUnlock = !hasPadlock || !k.PairPerms.UnlockRestraintSets;
        if (CkGui.IconTextButton(FAI.Unlock, unlockTxt, width, true, disableUnlock, id: "##RestraintUnlockBtn"))
            ToggleRestraintAction(SlotAction.Unlock);
        CkGui.AttachTooltip(unlockTT);

        if (_restraintOpenAction is SlotAction.Unlock)
        {
            using (ImRaii.Child("##RestraintUnlockChild", new Vector2(width, ImGui.GetFrameHeight())))
                _restraintLockCombo.DrawUnlockCombo("##WinUnlockRestraint", width, 0, unlockTxt, unlockTT);
            ImGui.Separator();
        }

        // Remove Restraint
        var disableRemove = !hasItem || hasPadlock || !k.PairPerms.RemoveRestraintSets;
        if (CkGui.IconTextButton(FAI.TimesCircle, removeTxt, width, true, disableRemove, id: "##RestraintRemoveBtn"))
            ToggleRestraintAction(SlotAction.Remove);
        CkGui.AttachTooltip(removeTT);

        if (_restraintOpenAction is SlotAction.Remove)
        {
            if (ImGui.Button("Remove Restraint##WinConfirmRemoveRestraint", new Vector2(width, ImGui.GetFrameHeight())))
            {
                UiService.SetUITask(async () =>
                {
                    var result = await _hub.UserChangeKinksterActiveRestraint(new(k.User, DataUpdateType.Removed)).ConfigureAwait(false);
                    if (result.ErrorCode is not GagSpeakApiEc.Success)
                        _logger.LogDebug($"Failed to Remove {dispName}'s Restraint Set. ({result})", LogFilter.StickyUI);
                    else
                        _restraintOpenAction = SlotAction.None;
                });
            }
        }
    }

    private void ToggleRestraintAction(SlotAction act)
        => _restraintOpenAction = _restraintOpenAction == act ? SlotAction.None : act;

    private void SyncPendingLayerChanges()
    {
        var activeId = Kinkster.ActiveRestraint.Identifier;
        var activeLayers = Kinkster.ActiveRestraint.ActiveLayers;

        if (_trackedRestraintId != activeId)
        {
            _trackedRestraintId = activeId;
            _trackedActiveLayers = activeLayers;
            _addedLayers = RestraintLayer.None;
            _removedLayers = RestraintLayer.None;
            _restraintOpenAction = SlotAction.None;
            return;
        }

        if (_trackedActiveLayers != activeLayers)
        {
            // Clear pending deltas that are now already satisfied by the server state.
            _addedLayers &= ~activeLayers;
            _removedLayers &= activeLayers;
            _trackedActiveLayers = activeLayers;
        }
    }

    private void DrawRestraintLayersControls(string dispName, float width)
    {
        SyncPendingLayerChanges();

        CkGui.FramedIconText(FAI.LayerGroup);
        CkGui.TextFrameAlignedInline("Restraint Layers");

        var k = Kinkster;
        var hasItem = k.ActiveRestraint.Identifier != Guid.Empty;
        if (!hasItem)
        {
            CkGui.ColorText("Apply a Restraint Set to view and toggle layers.", ImGuiColors.DalamudGrey);
            using (ImRaii.Disabled(true))
                CkGui.IconTextButton(FAI.Check, "Apply Layers", width);
            return;
        }

        if (!k.LightCache.Restraints.TryGetValue(k.ActiveRestraint.Identifier, out var restraintInfo))
        {
            CkGui.ColorText("No layer data cached for active Restraint Set.", ImGuiColors.DalamudGrey);
            using (ImRaii.Disabled(true))
                CkGui.IconTextButton(FAI.Check, "Apply Layers", width);
            return;
        }

        if (restraintInfo.Layers.Count == 0)
        {
            CkGui.ColorText("This Restraint Set has no layers.", ImGuiColors.DalamudGrey);
            using (ImRaii.Disabled(true))
                CkGui.IconTextButton(FAI.Check, "Apply Layers", width);
            return;
        }

        var hasPadlock = k.ActiveRestraint.Padlock is not Padlocks.None;
        var canApplyLayers = hasPadlock ? k.PairPerms.ApplyLayersWhileLocked : k.PairPerms.ApplyLayers;
        var canRemoveLayers = hasPadlock ? k.PairPerms.RemoveLayersWhileLocked : k.PairPerms.RemoveLayers;

        var currentLayers = k.ActiveRestraint.ActiveLayers;
        var wdl = ImGui.GetWindowDrawList();
        var layerCount = Math.Min(restraintInfo.Layers.Count, Constants.MaxRestraintLayers);

        for (var i = 0; i < layerCount; i++)
        {
            var flag = (RestraintLayer)(1 << i);
            var layer = restraintInfo.Layers[i];
            var layerName = !layer.Label.IsNullOrWhitespace() ? layer.Label : $"Layer {i + 1}";
            var (slotLabel, slotTooltip) = GetLayerSlotInfo(layer);

            var originallyActive = currentLayers.HasAny(flag);
            var effectiveState = ((_addedLayers | (currentLayers & ~_removedLayers)) & flag) != 0;
            var isChanged = _addedLayers.HasAny(flag) || _removedLayers.HasAny(flag);

            // Disable toggling if turning ON without apply perm or turning OFF without remove perm (unless reverting an unapplied local edit).
            var blockToggle = !isChanged && (originallyActive ? !canRemoveLayers : !canApplyLayers);

            var padX = 5f * ImGuiHelpers.GlobalScale;
            var padY = 2f * ImGuiHelpers.GlobalScale;
            var rowHeight = ImGui.GetFrameHeight() + padY * 2f;
            var rowBg = isChanged
                            ? MakeSubtleCardBg(ImGuiColors.HealerGreen, 0.14f, 0.60f)
                            : EmptyCardBg();
            var rowBorder = isChanged
                                ? MakeSubtleBorder(ImGuiColors.HealerGreen, 0.70f)
                                : EmptyCardBorder();

            using (var row = CkRaii.FramedChild($"##LayerRow_{i}", new Vector2(width, rowHeight), rowBg, rowBorder, 4f,
                                                1f,
                                                wFlags: WFlags.NoScrollbar | WFlags.NoScrollWithMouse))
            {
                var rowOrigin = ImGui.GetCursorScreenPos();
                var innerLeft = rowOrigin.X + padX;
                var innerRight = rowOrigin.X + width - padX;
                var contentY = rowOrigin.Y + padY;

                ImGui.SetCursorScreenPos(new Vector2(innerLeft, contentY));
                using (ImRaii.Disabled(blockToggle))
                using (ImRaii.PushColor(ImGuiCol.CheckMark, ImGuiColors.HealerGreen, isChanged))
                {
                    if (ImGui.Checkbox($"##LayerToggle_{i}", ref effectiveState))
                    {
                        if (effectiveState == originallyActive)
                        {
                            _addedLayers &= ~flag;
                            _removedLayers &= ~flag;
                        }
                        else if (effectiveState)
                        {
                            _addedLayers |= flag;
                            _removedLayers &= ~flag;
                        }
                        else
                        {
                            _removedLayers |= flag;
                            _addedLayers &= ~flag;
                        }
                    }

                    if (!effectiveState && isChanged)
                        wdl.AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetColorU32(ImGuiColors.HealerGreen), ImGui.GetStyle().FrameRounding);
                }

                var spacingX = ImGui.GetStyle().ItemInnerSpacing.X;
                var afterCheckX = ImGui.GetItemRectMax().X + spacingX;
                var remainingW = Math.Max(20f, innerRight - afterCheckX);

                var slotTagText = $"[{slotLabel}]";
                var slotTagW = Math.Min(ImGui.CalcTextSize(slotTagText).X, remainingW * 0.55f);
                var nameMaxW = Math.Max(16f, remainingW - slotTagW - spacingX);

                ImGui.SetCursorScreenPos(new Vector2(afterCheckX, contentY));
                DrawClippedTextFrameAligned(layerName, nameMaxW,
                                            originallyActive || effectiveState
                                                ? ImGuiColors.DalamudWhite
                                                : new Vector4(0.74f, 0.74f, 0.78f, 1f));

                ImGui.SetCursorScreenPos(new Vector2(innerRight - slotTagW, contentY));
                DrawClippedTextFrameAligned(slotTagText, slotTagW, new Vector4(0.94f, 0.84f, 0.48f, 1f));
            }

            var permNote = blockToggle
                ? $"--SEP----COL--Permission Denied ({(originallyActive ? "Remove Layers" : "Apply Layers")})--COL--"
                : string.Empty;
            CkGui.AttachTooltip($"Layer {i + 1}: {layerName}--NL--Slot: {slotLabel}{slotTooltip}{permNote}", color: ImGuiColors.ParsedPink);
        }

        ImGui.Spacing();
        var validChanges = (_addedLayers != RestraintLayer.None && canApplyLayers) || (_removedLayers != RestraintLayer.None && canRemoveLayers);
        var blockedByPerms = (_addedLayers != RestraintLayer.None && !canApplyLayers) || (_removedLayers != RestraintLayer.None && !canRemoveLayers);

        if (CkGui.IconTextButton(FAI.Check, "Apply Layers", width, disabled: !validChanges || blockedByPerms, id: "##ApplyRestraintLayersBtn"))
        {
            var toAdd = _addedLayers;
            var toRemove = _removedLayers;
            _addedLayers = RestraintLayer.None;
            _removedLayers = RestraintLayer.None;

            ApplyRestraintLayerDelta(dispName, currentLayers, toAdd, toRemove);
        }
        CkGui.AttachTooltip(validChanges && !blockedByPerms
            ? $"Apply selected layer changes to {dispName}'s Restraint Set."
            : "Toggle one or more permitted layers above to apply changes.");
    }

    private void ApplyRestraintLayerDelta(string dispName, RestraintLayer current, RestraintLayer added, RestraintLayer removed)
    {
        var k = Kinkster;
        UiService.SetUITask(async () =>
        {
            if (added != RestraintLayer.None && removed == RestraintLayer.None)
            {
                var dto = new PushKinksterActiveRestraint(k.User, DataUpdateType.LayersApplied) { ActiveLayers = current | added };
                var res = await _hub.UserChangeKinksterActiveRestraint(dto).ConfigureAwait(false);
                HandleLayerResult(res, dispName, "ApplyLayer");
            }
            else if (removed != RestraintLayer.None && added == RestraintLayer.None)
            {
                var dto = new PushKinksterActiveRestraint(k.User, DataUpdateType.LayersRemoved) { ActiveLayers = current & ~removed };
                var res = await _hub.UserChangeKinksterActiveRestraint(dto).ConfigureAwait(false);
                HandleLayerResult(res, dispName, "RemoveLayer");
            }
            else if (added != RestraintLayer.None && removed != RestraintLayer.None)
            {
                var target = (current | added) & ~removed;
                var swapDto = new PushKinksterActiveRestraint(k.User, DataUpdateType.LayersChanged) { ActiveLayers = target };
                var res = await _hub.UserChangeKinksterActiveRestraint(swapDto).ConfigureAwait(false);
                if (res.ErrorCode is GagSpeakApiEc.BadUpdateKind)
                {
                    var afterRem = current & ~removed;
                    var remRes = await _hub.UserChangeKinksterActiveRestraint(
                        new PushKinksterActiveRestraint(k.User, DataUpdateType.LayersRemoved) { ActiveLayers = afterRem }).ConfigureAwait(false);
                    if (remRes.ErrorCode is not GagSpeakApiEc.Success)
                    {
                        HandleLayerResult(remRes, dispName, "RemoveLayer");
                        return;
                    }
                    var addRes = await _hub.UserChangeKinksterActiveRestraint(
                        new PushKinksterActiveRestraint(k.User, DataUpdateType.LayersApplied) { ActiveLayers = afterRem | added }).ConfigureAwait(false);
                    HandleLayerResult(addRes, dispName, "ApplyLayer");
                }
                else
                {
                    HandleLayerResult(res, dispName, "SwapLayers");
                }
            }
        });
    }

    private void HandleLayerResult(HubResponse result, string dispName, string actionName)
    {
        if (result.ErrorCode is GagSpeakApiEc.Success)
        {
            _logger.LogDebug($"Performed {actionName} on {dispName}'s Restraint Set.", LogFilter.StickyUI);
            return;
        }

        _logger.LogError($"Failed to perform {actionName} on {dispName}: {result}");
        Svc.Toasts.ShowError(result.ErrorCode switch
        {
            GagSpeakApiEc.BadUpdateKind => "Invalid Update Kind. Please try again.",
            GagSpeakApiEc.InvalidLayer => "Attempted to modify an invalid layer.",
            GagSpeakApiEc.LackingPermissions => "You do not have permission to perform this action.",
            GagSpeakApiEc.NoActiveItem => "No active Restraint Set is present.",
            _ => $"Layer Update Error: {result.ErrorCode}."
        });
    }

    private static (string SlotLabel, string ExtraTooltip) GetLayerSlotInfo(KinksterLayerBase layer)
    {
        if (layer is KinksterLayerRestriction rLayer)
        {
            if (rLayer.ItemRef is { } itemRef && EquipSlotExtensions.EqdpSlots.Contains(itemRef.Slot))
            {
                var isOverlayEmpty = itemRef.GlamItem.ItemId == ItemSvc.NothingItem(itemRef.Slot).ItemId
                    && rLayer.Flags.HasAny(RestraintFlags.IsOverlay);
                if (!rLayer.Flags.HasAny(RestraintFlags.Glamour) || isOverlayEmpty)
                    return ("No Slot", $"--NL--Item: {itemRef.GlamItem.Name} (Glamour not applied)");

                return (FriendlySlotName(itemRef.Slot), $"--NL--Glamour: {itemRef.GlamItem.Name}");
            }
            return ("No Slot", string.Empty);
        }

        if (layer is KinksterLayerMod mLayer)
            return ("Mod Only", mLayer.ModName.IsNullOrWhitespace() ? string.Empty : $"--NL--Mod: {mLayer.ModName}");

        return ("Unknown", string.Empty);
    }
    #endregion Column 1: Restraint & Layers

    #region Column 2: Central Slots, 3 Gags & 5 Restrictions
    private void DrawIntuitiveSlotsView(Vector2 region)
    {
        using var header = CkRaii.HeaderChild("Equipment & Accessory Slots", region,
                                              HeaderFlags.AlignCenter | HeaderFlags.SizeIncludesHeader);
        using var inner = CkRaii.Child("##SlotsGridInner", ImGui.GetContentRegionAvail(),
                                       wFlags: WFlags.NoScrollbar | WFlags.NoScrollWithMouse);

        var avail = ImGui.GetContentRegionAvail();
        var spacing = ImGui.GetStyle().ItemSpacing;
        var colWidth = MathF.Floor((avail.X - spacing.X) * 0.5f);
        var cardHeight = Math.Max(CkStyle.TwoRowHeight(), MathF.Floor((avail.Y - spacing.Y * 4f) / 5f));

        for (var row = 0; row < 5; row++)
        {
            DrawSlotCard(BodySlots[row], new Vector2(colWidth, cardHeight));
            ImGui.SameLine();
            DrawSlotCard(AccessorySlots[row], new Vector2(colWidth, cardHeight));
        }
    }

    private void DrawSlotCard(EquipSlot slot, Vector2 size)
    {
        var occ = _slotOccupancies.TryGetValue(slot, out var found)
            ? found
            : new SlotOccupancy(SlotOccupantKind.Empty, "Empty", ItemSvc.NothingItem(slot), $"{FriendlySlotName(slot)}: Empty");

        var (accentVec, badgeText) = occ.Kind switch
        {
            SlotOccupantKind.Gag => (new Vector4(0.96f, 0.52f, 0.82f, 1f), "Gag"),
            SlotOccupantKind.Restriction => (new Vector4(0.48f, 0.78f, 1.00f, 1f), "Restriction"),
            SlotOccupantKind.RestraintLayer => (new Vector4(1.00f, 0.72f, 0.36f, 1f), "Layer"),
            SlotOccupantKind.RestraintSet => (new Vector4(0.94f, 0.84f, 0.48f, 1f), "Restraint"),
            _ => (ImGuiColors.DalamudGrey2, string.Empty),
        };

        var bgCol = occ.Kind is SlotOccupantKind.Empty
                        ? EmptyCardBg()
                        : MakeSubtleCardBg(accentVec, 0.12f, 0.62f);
        var borderCol = occ.Kind is SlotOccupantKind.Empty
                            ? EmptyCardBorder()
                            : MakeSubtleBorder(accentVec, 0.48f);

        using (var card = CkRaii.FramedChildPaddedWH($"##SlotCard_{slot}", size, bgCol, borderCol, 6f, 1f))
        {
            var innerSize = card.InnerRegion;
            var innerOrigin = ImGui.GetCursorScreenPos();
            var spacingX = ImGui.GetStyle().ItemInnerSpacing.X;

            var iconDim = Math.Max(ImGui.GetFrameHeight(), Math.Min(innerSize.Y, CkStyle.TwoRowHeight()));
            var iconOffsetY = Math.Max(0f, (innerSize.Y - iconDim) * 0.5f);

            ImGui.SetCursorScreenPos(new Vector2(innerOrigin.X, innerOrigin.Y + iconOffsetY));
            occ.IconItem.DrawIcon(_textures, new Vector2(iconDim), slot, 4f);

            var textStartX = innerOrigin.X + iconDim + spacingX;
            var textWidth = Math.Max(20f, innerSize.X - iconDim - spacingX);
            var lineH = ImGui.GetTextLineHeight();
            var lineGap = 2f * ImGuiHelpers.GlobalScale;
            var totalTextH = lineH * 2f + lineGap;
            var textStartY = innerOrigin.Y + Math.Max(0f, (innerSize.Y - totalTextH) * 0.5f);

            // Row 1: Slot Name on the left + optional source badge right-aligned inside the card bounds
            var slotTitle = FriendlySlotName(slot);
            if (!string.IsNullOrEmpty(badgeText))
            {
                var tagStr = $"[{badgeText}]";
                var tagW = ImGui.CalcTextSize(tagStr).X;
                var clampedTagW = Math.Min(tagW, textWidth * 0.55f);
                var titleMaxW = Math.Max(14f, textWidth - clampedTagW - spacingX);

                ImGui.SetCursorScreenPos(new Vector2(textStartX, textStartY));
                DrawClippedText(slotTitle, titleMaxW, new Vector4(0.84f, 0.84f, 0.88f, 1f));

                var badgeX = textStartX + textWidth - clampedTagW;
                ImGui.SetCursorScreenPos(new Vector2(badgeX, textStartY));
                DrawClippedText(tagStr, clampedTagW, accentVec);
            }
            else
            {
                ImGui.SetCursorScreenPos(new Vector2(textStartX, textStartY));
                DrawClippedText(slotTitle, textWidth, new Vector4(0.76f, 0.76f, 0.80f, 1f));
            }

            // Row 2: Occupying item name (empty / restraint set / restraint layer / restriction / gag)
            ImGui.SetCursorScreenPos(new Vector2(textStartX, textStartY + lineH + lineGap));
            var occColor = occ.Kind is SlotOccupantKind.Empty
                               ? new Vector4(0.56f, 0.56f, 0.60f, 1f)
                               : ImGuiColors.DalamudWhite;
            DrawClippedText(occ.DisplayText, textWidth, occColor);
        }

        CkGui.AttachTooltip(occ.Tooltip, color: ImGuiColors.ParsedPink);
    }

    private void DrawGagSlotsPanel(string dispName, Vector2 region)
    {
        using var header =
            CkRaii.HeaderChild("Gag Slots", region, HeaderFlags.AlignCenter | HeaderFlags.SizeIncludesHeader);

        using var onlineGuard = ImRaii.Disabled(!Kinkster.IsOnline);

        for (var i = 0; i < Constants.MaxGagSlots; i++)
        {
            var cardWidth = ImGui.GetContentRegionAvail().X;
            DrawSingleGagSlot(i, dispName, cardWidth);
        }
    }

    private void DrawSingleGagSlot(int layerIdx, string dispName, float width)
    {
        var k = Kinkster;
        var slot = k.ActiveGags.GagSlots[layerIdx];
        var hasGag = slot.GagItem is not GagType.None;
        var hasPadlock = slot.Padlock is not Padlocks.None;
        var gagName = hasGag ? slot.GagItem.GagName() : "Empty";
        var openAct = _gagOpenActions[layerIdx];

        var stateIcon = !hasGag ? FAI.Expand : !hasPadlock ? FAI.CommentDots : FAI.Lock;
        var borderCol = hasPadlock
                            ? MakeSubtleBorder(ImGuiColors.DalamudYellow, 0.65f)
                            : hasGag
                                ? MakeSubtleBorder(new Vector4(0.96f, 0.52f, 0.82f, 1f), 0.55f)
                                : EmptyCardBorder();
        var bgCol = hasGag
                        ? MakeSubtleCardBg(new Vector4(0.96f, 0.52f, 0.82f, 1f), 0.10f, 0.58f)
                        : EmptyCardBg();

        var extraRowsH = openAct switch
        {
            SlotAction.Apply => ImGui.GetFrameHeightWithSpacing(),
            SlotAction.Lock => CkStyle.GetFrameRowsHeight(3) + ImGui.GetStyle().ItemSpacing.Y,
            SlotAction.Unlock => ImGui.GetFrameHeightWithSpacing(),
            SlotAction.Remove => ImGui.GetFrameHeightWithSpacing(),
            _ => 0f,
        };
        var baseCardH = ImGui.GetTextLineHeightWithSpacing() * 2 + ImGui.GetFrameHeight();

        using var id = ImRaii.PushId($"GagSlot_{layerIdx}");
        using var card = CkRaii.FramedChildPaddedW($"##GagCard_{layerIdx}", width, baseCardH + extraRowsH, bgCol,
                                                   borderCol, 6f, 1f,
                                                   wFlags: WFlags.NoScrollbar | WFlags.NoScrollWithMouse);
        var innerW = ImGui.GetContentRegionAvail().X;

        // Header line: Gag Slot # + active Gag name
        var iconSize = ImGui.GetTextLineHeight() * 1.8f;
        var hasImage = hasGag && TextureManagerEx.GagImage(slot.GagItem) is { };
        if (hasImage && TextureManagerEx.GagImage(slot.GagItem) is { } gagWrap)
        {
            var imgPos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(iconSize));
            ImGui.GetWindowDrawList().AddDalamudImageRounded(gagWrap, imgPos, new Vector2(iconSize), 4f);
            ImUtf8.SameLineInner();
        }

        using (ImRaii.Group())
        {
            var textAvailW = hasImage ? Math.Max(20f, innerW - iconSize - ImGui.GetStyle().ItemInnerSpacing.X) : innerW;
            CkGui.IconText(stateIcon, hasPadlock ? ImGuiColors.DalamudYellow : hasGag ? ImGuiColors.ParsedPink : ImGuiColors.DalamudGrey);
            ImUtf8.SameLineInner();
            CkGui.ColorText($"Gag {layerIdx + 1}:", ImGuiColors.DalamudGrey);
            ImUtf8.SameLineInner();
            DrawClippedText(gagName, Math.Max(20f, textAvailW - ImGui.CalcTextSize($"Gag {layerIdx + 1}: ").X - ImGui.GetFrameHeight()),
                hasGag ? ImGuiColors.DalamudWhite : ImGuiColors.DalamudGrey2);

            if (hasPadlock)
            {
                var lockLine = slot.Padlock.IsTimerLock()
                    ? $"{slot.Padlock.ToName()} ({slot.Timer.ToGsRemainingTimeFancy()})"
                    : slot.Padlock.ToName();
                DrawClippedText(lockLine, textAvailW, ImGuiColors.DalamudYellow);
            }
            else if (hasGag && k.LightCache.Gags.TryGetValue(slot.GagItem, out var gagCache) && gagCache.IsEnabled && EquipSlotExtensions.EqdpSlots.Contains(gagCache.Slot))
            {
                DrawClippedText($"Slot: {FriendlySlotName(gagCache.Slot)}", textAvailW, ImGuiColors.DalamudGrey);
            }
            else
            {
                DrawClippedText("Unlocked", textAvailW, ImGuiColors.DalamudGrey2);
            }
        }

        // Action buttons row (switch all 4 buttons together to icon-only if any label wouldn't fit comfortably)
        var btnSpacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var btnW = MathF.Floor((innerW - btnSpacing * 3f) / 3f);
        var gagIconsOnly = true;

        var applyTT = hasGag ? $"Swap {dispName}'s {gagName} on Gag Slot {layerIdx + 1}." : $"Apply a Gag to {dispName} on Gag Slot {layerIdx + 1}.";
        var lockTT = hasPadlock ? $"Locked with {slot.Padlock.ToName()}." : hasGag ? $"Lock {dispName}'s {gagName}." : "No Gag to lock.";
        var unlockTT = hasPadlock
                           ? $"Locked with {slot.Padlock.ToName()}. Attempt to unlock {dispName}'s {gagName}."
                           : "No Padlock to unlock.";
        var removeTT = hasGag ? $"Remove {dispName}'s {gagName}." : "Nothing to remove.";

        DrawActionToggleBtn(FAI.CommentDots, "Apply", btnW, openAct is SlotAction.Apply, !k.PairPerms.ApplyGags || !slot.CanApply(),
                            applyTT, () => ToggleGagAction(layerIdx, SlotAction.Apply), gagIconsOnly);
        ImUtf8.SameLineInner();
        if (!hasPadlock)
        {
            DrawActionToggleBtn(FAI.Lock, "Lock", btnW, openAct is SlotAction.Lock,
                                !k.PairPerms.LockGags || !slot.CanLock(),
                                lockTT, () => ToggleGagAction(layerIdx, SlotAction.Lock), gagIconsOnly);
        }
        else
        {
            DrawActionToggleBtn(FAI.Unlock, "Unlock", btnW, openAct is SlotAction.Unlock,
                                !slot.CanUnlock() || !k.PairPerms.UnlockGags,
                                unlockTT, () => ToggleGagAction(layerIdx, SlotAction.Unlock), gagIconsOnly);
        }

        ImUtf8.SameLineInner();
        DrawActionToggleBtn(FAI.TimesCircle, "Remove", btnW, openAct is SlotAction.Remove, !slot.CanRemove() || !k.PairPerms.RemoveGags,
                            removeTT, () => ToggleGagAction(layerIdx, SlotAction.Remove), gagIconsOnly);

        // Expanded action input area
        switch (openAct)
        {
            case SlotAction.Apply:
                _gagCombos[layerIdx].DrawComboButton($"##ApplyGag_{layerIdx}", innerW, layerIdx, "Apply", "Select a Gag to Apply");
                break;

            case SlotAction.Lock:
                _gagLocks[layerIdx].DrawLockCombo($"##LockGag_{layerIdx}", innerW, layerIdx, string.Empty, lockTT, false);
                break;

            case SlotAction.Unlock:
                _gagLocks[layerIdx].DrawUnlockCombo($"##UnlockGag_{layerIdx}", innerW, layerIdx, string.Empty, unlockTT);
                break;

            case SlotAction.Remove:
                if (ImGui.Button($"Confirm Remove##RemoveGag_{layerIdx}", new Vector2(innerW, ImGui.GetFrameHeight())))
                {
                    var dto = new PushKinksterActiveGagSlot(k.User, DataUpdateType.Removed)
                    {
                        Layer = layerIdx,
                        Gag = GagType.None,
                        Enabler = MainHub.UID,
                    };
                    UiService.SetUITask(async () =>
                    {
                        var result = await _hub.UserChangeKinksterActiveGag(dto).ConfigureAwait(false);
                        if (result.ErrorCode is not GagSpeakApiEc.Success)
                            _logger.LogDebug($"Failed to Remove ({slot.GagItem.GagName()}) on {dispName}, Reason:{result}", LogFilter.StickyUI);
                        else
                            _gagOpenActions[layerIdx] = SlotAction.None;
                    });
                }
                break;
        }
    }

    private void ToggleGagAction(int layerIdx, SlotAction act)
        => _gagOpenActions[layerIdx] = _gagOpenActions[layerIdx] == act ? SlotAction.None : act;

    private void DrawHorizontalRestrictionsPanel(string dispName, Vector2 region)
    {
        using var header = CkRaii.HeaderChild("Restriction Slots", region,
                                              HeaderFlags.AlignCenter | HeaderFlags.SizeIncludesHeader);

        using var onlineGuard = ImRaii.Disabled(!Kinkster.IsOnline);

        var startPos = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var style = ImGui.GetStyle();
        var colGap = style.CellPadding.X * 2f;
        var colCount = Constants.MaxRestrictionSlots;
        var colW = MathF.Floor((avail.X - colGap * (colCount - 1)) / colCount);
        var wdl = ImGui.GetWindowDrawList();
        var dividerCol = ImGui.GetColorU32(ImGuiCol.TableBorderLight);
        var maxBottomY = startPos.Y;

        for (var i = 0; i < colCount; i++)
        {
            var colX = startPos.X + i * (colW + colGap);
            if (i > 0)
            {
                var divX = colX - colGap * 0.5f;
                wdl.AddLine(new Vector2(divX, startPos.Y), new Vector2(divX, startPos.Y + avail.Y), dividerCol, 1f);
            }

            ImGui.SetCursorScreenPos(new Vector2(colX, startPos.Y));
            using (ImRaii.Group())
                DrawSingleRestrictionSlotHorizontal(i, dispName, colW);
            var bottomY = ImGui.GetItemRectMax().Y;
            if (bottomY > maxBottomY)
                maxBottomY = bottomY;
        }

        // Advance cursor below the tallest slot so HeaderChild's layout bounds are accurate.
        ImGui.SetCursorScreenPos(new Vector2(startPos.X, maxBottomY));
    }

    private void DrawSingleRestrictionSlotHorizontal(int layerIdx, string dispName, float width)
    {
        var k = Kinkster;
        var slot = k.ActiveRestrictions.Restrictions[layerIdx];
        var hasItem = slot.Identifier != Guid.Empty;
        var hasPadlock = slot.Padlock is not Padlocks.None;
        var hasCache = hasItem && k.LightCache.Restrictions.TryGetValue(slot.Identifier, out var cacheItem);
        k.LightCache.Restrictions.TryGetValue(slot.Identifier, out var resInfo);

        var itemName = hasItem
            ? (resInfo is not null && !resInfo.Label.IsNullOrWhitespace() ? resInfo.Label : "Active Restriction")
            : "Empty";
        var targetSlotName = hasCache && resInfo is not null && resInfo.IsEnabled && EquipSlotExtensions.EqdpSlots.Contains(resInfo.Slot)
            ? FriendlySlotName(resInfo.Slot)
            : hasItem ? "No Slot" : "—";

        var stateIcon = !hasItem ? FAI.Expand : !hasPadlock ? FAI.Tshirt : FAI.Lock;
        var openAct = _restrictionOpenActions[layerIdx];

        using var id = ImRaii.PushId($"ResSlot_{layerIdx}");

        // Header line
        var skyBlue = new Vector4(0.48f, 0.78f, 1.00f, 1f);
        CkGui.IconText(
            stateIcon,
            hasPadlock ? ImGuiColors.DalamudYellow : hasItem ? skyBlue : new Vector4(0.76f, 0.76f, 0.80f, 1f));
        ImUtf8.SameLineInner();
        CkGui.ColorText($"Slot {layerIdx + 1}", new Vector4(0.84f, 0.84f, 0.88f, 1f));

        // Item Name
        DrawClippedText(itemName, width, hasItem ? ImGuiColors.DalamudWhite : new Vector4(0.56f, 0.56f, 0.60f, 1f));
        if (hasItem)
            CkGui.AttachTooltip($"Slot {layerIdx + 1}: {itemName} ({targetSlotName})");

        // Slot / Lock line
        if (hasPadlock)
        {
            var lockStr = slot.Padlock.IsTimerLock()
                ? $"{slot.Padlock.ToName()} ({slot.Timer.ToGsRemainingTimeFancy()})"
                : slot.Padlock.ToName();
            DrawClippedText(lockStr, width, ImGuiColors.DalamudYellow);
            CkGui.AttachTooltip($"Locked with {slot.Padlock.ToName()}" +
                (slot.Padlock.IsTimerLock() ? $"--SEP----COL--{slot.Timer.ToGsRemainingTimeFancy()}" : string.Empty), color: ImGuiColors.ParsedPink);
        }
        else
        {
            DrawClippedText($"Occupies: {targetSlotName}", width, new Vector4(0.72f, 0.72f, 0.76f, 1f));
        }

        // Action bar adapts between icon+text and icon-only uniformly across all 4 buttons
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var btnW = MathF.Floor((width - spacing * 3f) / 3f);
        var resIconsOnly = true;

        var applyTT = hasItem ? $"Swap Restriction on Slot {layerIdx + 1} ({itemName})." : $"Apply a Restriction to {dispName} on Slot {layerIdx + 1}.";
        var lockTT = hasPadlock ? $"Locked with {slot.Padlock.ToName()}." : hasItem ? $"Lock {dispName}'s {itemName}." : "No Restriction to lock.";
        var unlockTT = hasPadlock
                           ? $"Locked with {slot.Padlock.ToName()}. Attempt to unlock {dispName}'s {itemName}."
                           : "No Padlock to unlock.";
        var removeTT = hasItem ? $"Remove {dispName}'s {itemName}." : "Nothing to remove.";

        DrawActionToggleBtn(FAI.CommentDots, "Apply", btnW, openAct is SlotAction.Apply,
                            !slot.CanApply() || !k.PairPerms.ApplyRestrictions, applyTT,
                            () => ToggleRestrictionAction(layerIdx, SlotAction.Apply), resIconsOnly);
        ImUtf8.SameLineInner();
        if (!hasPadlock)
        {
            DrawActionToggleBtn(FAI.Lock, "Lock", btnW, openAct is SlotAction.Lock,
                                !slot.CanLock() || !k.PairPerms.LockRestrictions, lockTT,
                                () => ToggleRestrictionAction(layerIdx, SlotAction.Lock), resIconsOnly);
        }
        else
        {
            DrawActionToggleBtn(FAI.Unlock, "Unlock", btnW, openAct is SlotAction.Unlock,
                                !slot.CanUnlock() || !k.PairPerms.UnlockRestrictions, unlockTT,
                                () => ToggleRestrictionAction(layerIdx, SlotAction.Unlock), resIconsOnly);
        }

        ImUtf8.SameLineInner();
        DrawActionToggleBtn(FAI.TimesCircle, "Remove", btnW, openAct is SlotAction.Remove,
                            !slot.CanRemove() || !k.PairPerms.RemoveRestrictions, removeTT,
                            () => ToggleRestrictionAction(layerIdx, SlotAction.Remove), resIconsOnly);

        if (openAct is not SlotAction.None)
        {
            ImGui.Spacing();
            switch (openAct)
            {
                case SlotAction.Apply:
                    _restrictionCombos[layerIdx].DrawComboButton($"##ApplyRes_{layerIdx}", width, layerIdx, "Apply", applyTT);
                    break;

                case SlotAction.Lock:
                    _restrictionLocks[layerIdx].DrawLockCombo($"##LockRes_{layerIdx}", width, layerIdx, string.Empty, lockTT, false);
                    break;

                case SlotAction.Unlock:
                    _restrictionLocks[layerIdx].DrawUnlockCombo($"##UnlockRes_{layerIdx}", width, layerIdx, string.Empty, unlockTT);
                    break;

                case SlotAction.Remove:
                    if (ImGui.Button($"Remove##ConfirmRemRes_{layerIdx}", new Vector2(width, ImGui.GetFrameHeight())))
                    {
                        var dto = new PushKinksterActiveRestriction(k.User, DataUpdateType.Removed) { Layer = layerIdx };
                        UiService.SetUITask(async () =>
                        {
                            var result = await _hub.UserChangeKinksterActiveRestriction(dto).ConfigureAwait(false);
                            if (result.ErrorCode is not GagSpeakApiEc.Success)
                                _logger.LogDebug($"Failed to Remove Restriction Item on {dispName}, Reason:{result}", LogFilter.StickyUI);
                            else
                                _restrictionOpenActions[layerIdx] = SlotAction.None;
                        });
                    }
                    break;
            }
        }
    }

    private void ToggleRestrictionAction(int layerIdx, SlotAction act)
        => _restrictionOpenActions[layerIdx] = _restrictionOpenActions[layerIdx] == act ? SlotAction.None : act;
    #endregion Column 2: Central Slots, 3 Gags & 5 Restrictions

    #region Column 3: Remaining Interactions
    private void DrawRemainingInteractionsColumn(string dispName, Vector2 region)
    {
        using var container = CkRaii.HeaderChild("Interactions", region,
                                                 HeaderFlags.AlignCenter | HeaderFlags.SizeIncludesHeader);
        var width = ImGui.GetContentRegionAvail().X;

        if (Kinkster.IsOnline)
        {
            if (Kinkster.IsRendered)
            {
                _sidePanelPair.DrawLociActions(_cache, Kinkster, width, dispName);
                ImGui.Separator();
            }
            else
            {
                ImGui.TextUnformatted("Loci Actions");
                CkGui.ColorText($"({dispName} must be visible in range)", ImGuiColors.DalamudGrey);
                ImGui.Separator();
            }

            _sidePanelPair.DrawToyboxActions(_cache, Kinkster, width, dispName);
            ImGui.Separator();

            _sidePanelPair.DrawMiscActions(_cache, Kinkster, width, dispName);
            ImGui.Separator();
        }

        if (Kinkster.PairPerms.InHardcore)
        {
            if (Kinkster.IsOnline)
            {
                _sidePanelPair.DrawShockActions(_cache, Kinkster, width, dispName);
                ImGui.Separator();
            }

            _sidePanelPair.DrawHardcoreActions(_cache, Kinkster, dispName, width);
            ImGui.Separator();
        }
        else
        {
            ImGui.TextUnformatted("Shock & Hardcore Actions");
            CkGui.ColorText($"({dispName} is not in Hardcore mode)", ImGuiColors.DalamudGrey);
            ImGui.Separator();
        }

        _sidePanelPair.DrawIndividualPairFunctions(Kinkster, dispName, width);
    }
    #endregion Column 3: Remaining Interactions

    #region Slot Occupancy Calculation & UI Helpers
    private void UpdateSlotOccupancies()
    {
        _slotOccupancies.Clear();
        var k = Kinkster;

        // Matches GlamourCache / CombinedCacheKey descending precedence:
        // 1. Gags (Layer 2 -> 0)
        if (k.PairGlobals.GagVisuals)
        {
            for (var i = k.ActiveGags.GagSlots.Length - 1; i >= 0; i--)
            {
                var gagSlot = k.ActiveGags.GagSlots[i];
                if (gagSlot.GagItem is GagType.None)
                    continue;

                if (!k.LightCache.Gags.TryGetValue(gagSlot.GagItem, out var gagInfo) || !gagInfo.IsEnabled)
                    continue;

                if (!EquipSlotExtensions.EqdpSlots.Contains(gagInfo.Slot) || _slotOccupancies.ContainsKey(gagInfo.Slot))
                    continue;

                var gagName = gagSlot.GagItem.GagName();
                _slotOccupancies[gagInfo.Slot] = new SlotOccupancy(
                    SlotOccupantKind.Gag,
                    gagName,
                    gagInfo.GlamItem,
                    $"{FriendlySlotName(gagInfo.Slot)}--SEP--Occupied by Gag (Slot {i + 1}): --COL--{gagName}--COL----NL--Glamour: {gagInfo.GlamItem.Name}");
            }
        }

        // 2. Restrictions (Layer 4 -> 0)
        if (k.PairGlobals.RestrictionVisuals)
        {
            for (var i = k.ActiveRestrictions.Restrictions.Length - 1; i >= 0; i--)
            {
                var resSlot = k.ActiveRestrictions.Restrictions[i];
                if (resSlot.Identifier == Guid.Empty)
                    continue;

                if (!k.LightCache.Restrictions.TryGetValue(resSlot.Identifier, out var resInfo) || !resInfo.IsEnabled)
                    continue;

                if (!EquipSlotExtensions.EqdpSlots.Contains(resInfo.Slot) || _slotOccupancies.ContainsKey(resInfo.Slot))
                    continue;

                var resName = !resInfo.Label.IsNullOrWhitespace() ? resInfo.Label : "Restriction";
                _slotOccupancies[resInfo.Slot] = new SlotOccupancy(
                    SlotOccupantKind.Restriction,
                    resName,
                    resInfo.GlamItem,
                    $"{FriendlySlotName(resInfo.Slot)}--SEP--Occupied by Restriction (Slot {i + 1}): --COL--{resName}--COL----NL--Glamour: {resInfo.GlamItem.Name}");
            }
        }

        // 3. Restraint Set Layers (Layer 5 -> 1), then 4. Restraint Set Base Slots
        if (k.PairGlobals.RestraintSetVisuals
            && k.ActiveRestraint.Identifier != Guid.Empty
            && k.LightCache.Restraints.TryGetValue(k.ActiveRestraint.Identifier, out var restraint)
            && restraint.IsEnabled)
        {
            var setName = !restraint.Label.IsNullOrWhitespace() ? restraint.Label : "Restraint Set";

            // 3a. Active Restraint Layers (descending index)
            foreach (var layerIdx in k.ActiveRestraint.ActiveLayers.GetLayerIndices().OrderByDescending(x => x))
            {
                if (layerIdx < 0 || layerIdx >= restraint.Layers.Count)
                    continue;

                if (restraint.Layers[layerIdx] is not KinksterLayerRestriction rLayer)
                    continue;

                if (!rLayer.Flags.HasAny(RestraintFlags.Glamour) || rLayer.ItemRef is not { } itemRef)
                    continue;

                var slot = itemRef.Slot;
                if (!EquipSlotExtensions.EqdpSlots.Contains(slot) || _slotOccupancies.ContainsKey(slot))
                    continue;

                var isOverlayEmpty = itemRef.GlamItem.ItemId == ItemSvc.NothingItem(slot).ItemId
                    && rLayer.Flags.HasAny(RestraintFlags.IsOverlay);
                if (isOverlayEmpty)
                    continue;

                var layerName = !rLayer.Label.IsNullOrWhitespace() ? rLayer.Label : $"Layer {layerIdx + 1}";
                _slotOccupancies[slot] = new SlotOccupancy(
                    SlotOccupantKind.RestraintLayer,
                    layerName,
                    itemRef.GlamItem,
                    $"{FriendlySlotName(slot)}--SEP--Occupied by Restraint Layer ({setName}): --COL--{layerName}--COL----NL--Glamour: {itemRef.GlamItem.Name}");
            }

            // 3b. Base Restraint Set Slots
            foreach (var (slotKey, slotData) in restraint.SlotData)
            {
                if (!slotData.Flags.HasAny(RestraintFlags.Glamour))
                    continue;

                if (slotData is KinksterSlotBasic basic)
                {
                    if (!EquipSlotExtensions.EqdpSlots.Contains(slotKey) || _slotOccupancies.ContainsKey(slotKey))
                        continue;

                    var isOverlayEmpty = basic.GlamItem.ItemId == ItemSvc.NothingItem(slotKey).ItemId
                        && basic.Flags.HasAny(RestraintFlags.IsOverlay);
                    if (isOverlayEmpty)
                        continue;

                    _slotOccupancies[slotKey] = new SlotOccupancy(
                        SlotOccupantKind.RestraintSet,
                        setName,
                        basic.GlamItem,
                        $"{FriendlySlotName(slotKey)}--SEP--Occupied by Restraint Set: --COL--{setName}--COL----NL--Glamour: {basic.GlamItem.Name}");
                }
                else if (slotData is KinksterSlotAdv adv && adv.ItemRef is { } advRef)
                {
                    var targetSlot = EquipSlotExtensions.EqdpSlots.Contains(advRef.Slot) ? advRef.Slot : slotKey;
                    if (!EquipSlotExtensions.EqdpSlots.Contains(targetSlot) || _slotOccupancies.ContainsKey(targetSlot))
                        continue;

                    var isOverlayEmpty = advRef.GlamItem.ItemId == ItemSvc.NothingItem(targetSlot).ItemId
                        && adv.Flags.HasAny(RestraintFlags.IsOverlay);
                    if (isOverlayEmpty)
                        continue;

                    _slotOccupancies[targetSlot] = new SlotOccupancy(
                        SlotOccupantKind.RestraintSet,
                        setName,
                        advRef.GlamItem,
                        $"{FriendlySlotName(targetSlot)}--SEP--Occupied by Restraint Set: --COL--{setName}--COL----NL--Glamour: {advRef.GlamItem.Name}");
                }
            }
        }

        // 5. Remaining slots are Empty
        foreach (var slot in EquipSlotExtensions.EqdpSlots)
        {
            if (!_slotOccupancies.ContainsKey(slot))
            {
                _slotOccupancies[slot] = new SlotOccupancy(
                    SlotOccupantKind.Empty,
                    "Empty",
                    ItemSvc.NothingItem(slot),
                    $"{FriendlySlotName(slot)}: Empty");
            }
        }
    }

    private static uint EmptyCardBg()
        => ImGui.GetColorU32(new Vector4(0.06f, 0.06f, 0.08f, 0.45f));

    private static uint EmptyCardBorder()
        => ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.12f));

    private static uint MakeSubtleCardBg(Vector4 accent, float tintStrength, float alpha)
    {
        var darkBase = new Vector3(0.07f, 0.07f, 0.09f);
        var accentRgb = new Vector3(accent.X, accent.Y, accent.Z);
        var blended = Vector3.Lerp(darkBase, accentRgb, tintStrength);
        return ImGui.GetColorU32(new Vector4(blended.X, blended.Y, blended.Z, alpha));
    }

    private static uint MakeSubtleBorder(Vector4 accent, float alpha)
        => ImGui.GetColorU32(accent with { W = alpha });

    private static string FriendlySlotName(EquipSlot slot) => slot switch
    {
        EquipSlot.Head => "Head",
        EquipSlot.Body => "Body",
        EquipSlot.Hands => "Hands",
        EquipSlot.Legs => "Legs",
        EquipSlot.Feet => "Feet",
        EquipSlot.Ears => "Ears",
        EquipSlot.Neck => "Neck",
        EquipSlot.Wrists => "Wrists",
        EquipSlot.LFinger => "Left Ring",
        EquipSlot.RFinger => "Right Ring",
        _ => slot.ToName(),
    };

    private static void DrawActionToggleBtn(
        FAI icon, string label, float width, bool active, bool disabled, string tooltip, Action onClick,
        bool forceIconOnly = true)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.ParsedPink, active))
        {
            var showIconOnly = forceIconOnly || width < CkGui.IconTextButtonSize(icon, label);
            var clicked = showIconOnly
                ? DrawCenteredIconBtn(icon, $"##{label}", width, disabled)
                : CkGui.IconTextButton(icon, label, width, true, disabled);
            if (clicked)
                onClick();
        }
        CkGui.AttachTooltip(tooltip);
    }

    private static bool DrawCenteredIconBtn(FAI icon, string id, float width, bool disabled)
    {
        using var dis = ImRaii.Disabled(disabled);
        using var col = ImRaii.PushColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.PopupBg));
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(ImGui.GetFrameHeight(), width), ImGui.GetFrameHeight());
        var pressed = ImGui.Button(id, size);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconStr = icon.ToIconString();
            var txtSize = ImGui.CalcTextSize(iconStr);
            var txtPos = pos + (size - txtSize) * 0.5f;
            ImGui.GetWindowDrawList().AddText(txtPos, ImGui.GetColorU32(ImGuiCol.Text), iconStr);
        }
        return pressed;
    }

    private static void DrawClippedText(string text, float maxWidth, Vector4 color)
    {
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var w = Math.Max(1f, maxWidth);
        ImGui.Dummy(new Vector2(w, lineH));
        var wdl = ImGui.GetWindowDrawList();
        wdl.PushClipRect(pos, new Vector2(pos.X + w, pos.Y + lineH), true);
        wdl.AddText(pos, ImGui.GetColorU32(color), text);
        wdl.PopClipRect();
    }

    private static void DrawClippedTextFrameAligned(string text, float maxWidth, Vector4 color)
    {
        var pos = ImGui.GetCursorScreenPos();
        var frameH = ImGui.GetFrameHeight();
        var w = Math.Max(1f, maxWidth);
        var textY = pos.Y + (frameH - ImGui.GetTextLineHeight()) * 0.5f;
        ImGui.Dummy(new Vector2(w, frameH));
        var wdl = ImGui.GetWindowDrawList();
        wdl.PushClipRect(pos, new Vector2(pos.X + w, pos.Y + frameH), true);
        wdl.AddText(new Vector2(pos.X, textY), ImGui.GetColorU32(color), text);
        wdl.PopClipRect();
    }
    #endregion Slot Occupancy Calculation & UI Helpers
}
