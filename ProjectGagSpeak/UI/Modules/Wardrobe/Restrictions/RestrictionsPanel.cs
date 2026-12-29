using CkCommons;
using CkCommons.Gui;
using CkCommons.Raii;
using CkCommons.Textures;
using CkCommons.Widgets;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using GagSpeak.CustomCombos.Editor;
using GagSpeak.FileSystems;
using GagSpeak.Gui.Components;
using GagSpeak.PlayerClient;
using GagSpeak.Services;
using GagSpeak.Services.Mediator;
using GagSpeak.Services.Textures;
using GagSpeak.Services.Tutorial;
using GagSpeak.State.Managers;
using GagSpeak.State.Models;
using GagspeakAPI.Attributes;
using OtterGui.Text;

namespace GagSpeak.Gui.Wardrobe;

public partial class RestrictionsPanel : DisposableMediatorSubscriberBase
{
    private readonly RestrictionFileSelector _selector;
    private readonly ActiveItemsDrawer _activeItemDrawer;
    private readonly EquipmentDrawer _equipDrawer;
    private readonly ModPresetDrawer _modDrawer;
    private readonly AttributeDrawer _attributeDrawer;
    private readonly RestrictionManager _manager;
    private readonly UiThumbnailService _thumbnails;
    private readonly TutorialService _guides;
    private readonly SelfBondageService _selfBondage;

    private LociStatusCombo _statusCombo;
    private LociPresetCombo _presetCombo;
    public bool IsEditing => _manager.ItemInEditor != null;

    public RestrictionsPanel(
        ILogger<RestrictionsPanel> logger,
        GagspeakMediator mediator,
        RestrictionFileSelector selector,
        ActiveItemsDrawer activeItemDrawer,
        EquipmentDrawer equipDrawer,
        ModPresetDrawer modDrawer,
        AttributeDrawer traitsDrawer,
        RestrictionManager manager,
        HypnoEffectManager effectPresets,
        SelfBondageService selfBondage,
        UiThumbnailService thumbnails,
        TutorialService guides) : base(logger, mediator)
    {
        _selector = selector;
        _thumbnails = thumbnails;
        _attributeDrawer = traitsDrawer;
        _equipDrawer = equipDrawer;
        _modDrawer = modDrawer;
        _activeItemDrawer = activeItemDrawer;
        _manager = manager;
        _selfBondage = selfBondage;
        _guides = guides;

        _statusCombo = new LociStatusCombo(logger, 1.15f);
        _presetCombo = new LociPresetCombo(logger, 1.15f);
        _hypnoEditor = new HypnoEffectEditor("RestrictionEditor", effectPresets, guides);

        Mediator.Subscribe<TooltipSetItemToEditorMessage>(this, (msg) =>
        {
            if (_manager.ItemInEditor is { } editorItem)
            {
                editorItem.Glamour.Slot = msg.Slot;
                editorItem.Glamour.GameItem = msg.Item;
                Logger.LogDebug($"Set [{msg.Slot}] to [{msg.Item.Name}] on edited item [{editorItem.Label}]", LogFilter.Restraints);
            }
        });

        Mediator.Subscribe<ThumbnailImageSelected>(this, (msg) =>
        {
            if (msg.Folder is ImageDataType.Restrictions)
            {
                if (manager.Storage.TryGetRestriction(msg.SourceId, out var match))
                {
                    Logger.LogDebug($"Thumbnail updated for {match.Label} to {msg.FileName}");
                    manager.UpdateThumbnail(match, msg.FileName);
                }
            }
            else if (msg.Folder is ImageDataType.Blindfolds && manager.ItemInEditor is BlindfoldRestriction blindfold)
            {
                Logger.LogDebug($"Thumbnail updated for {blindfold.Label} to {blindfold.Properties.OverlayPath}");
                blindfold.Properties.OverlayPath = msg.FileName;
            }
            else if (msg.Folder is ImageDataType.Hypnosis && manager.ItemInEditor is HypnoticRestriction hypnoItem)
            {
                Logger.LogDebug($"Thumbnail updated for {hypnoItem.Label} to {hypnoItem.Properties.OverlayPath}");
                hypnoItem.Properties.OverlayPath = msg.FileName;
            }
        });
    }

    private HypnoEffectEditor _hypnoEditor;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _hypnoEditor.Dispose();
    }

    public void DrawContents(CkHeader.QuadDrawRegions drawRegions, float curveSize, WardrobeTabs tabMenu)
    {
        ImGui.SetCursorScreenPos(drawRegions.TopLeft.Pos);
        using (ImRaii.Child("RestrictionsTopLeft", drawRegions.TopLeft.Size))
            _selector.DrawFilterRow(drawRegions.TopLeft.SizeX);
        _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.Searching, WardrobeUI.LastPos, WardrobeUI.LastSize);

        ImGui.SetCursorScreenPos(drawRegions.BotLeft.Pos);
        using (ImRaii.Child("RestrictionsBottomLeft", drawRegions.BotLeft.Size, false, WFlags.NoScrollbar))
            _selector.DrawList(drawRegions.BotLeft.SizeX);
        _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.RestrictionList, WardrobeUI.LastPos, WardrobeUI.LastSize, gc =>
        {
            var cache = (RestrictionGuideCache)gc;
            _selector.SelectByValue(cache.TutorialHypnoItem!);
        });

        ImGui.SetCursorScreenPos(drawRegions.TopRight.Pos);
        using (ImRaii.Child("RestrictionsTopRight", drawRegions.TopRight.Size))
            tabMenu.Draw(drawRegions.TopRight.Size);

        // Draw the selected Item
        ImGui.SetCursorScreenPos(drawRegions.BotRight.Pos);
        using (ImRaii.Group())
        {
            DrawSelectedItemInfo(drawRegions.BotRight, curveSize);
            var lineTopLeft = ImGui.GetItemRectMin() - new Vector2(ImGui.GetStyle().WindowPadding.X, 0);
            var lineBotRight = lineTopLeft + new Vector2(ImGui.GetStyle().WindowPadding.X, ImGui.GetItemRectSize().Y);
            ImGui.GetWindowDrawList().AddRectFilled(lineTopLeft, lineBotRight, CkGui.Color(ImGuiColors.DalamudGrey));
        }

        _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.SelectedRestriction, WardrobeUI.LastPos, WardrobeUI.LastSize);

        // Shift down and draw the Active items
        var verticalShift = new Vector2(0, ImGui.GetItemRectSize().Y + ImGui.GetStyle().WindowPadding.Y * 3);
        ImGui.SetCursorScreenPos(drawRegions.BotRight.Pos + verticalShift);
        DrawActiveItemInfo(drawRegions.BotRight.Size - verticalShift);
        _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.Applying, WardrobeUI.LastPos, WardrobeUI.LastSize);
        _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.NoFreeSlots, WardrobeUI.LastPos, WardrobeUI.LastSize, _ =>
        {
            // end tutorial here, no more can be shown.
            var cache = (RestrictionGuideCache)_;
            _guides.SkipTutorial(TutorialType.Restrictions);
            cache.OnExit();
        });
    }

    public void DrawEditorContents(CkHeader.QuadDrawRegions drawRegions, float curveSize)
    {
        ImGui.SetCursorScreenPos(drawRegions.TopLeft.Pos);
        using (ImRaii.Child("RestrictionsTopLeft", drawRegions.TopLeft.Size))
            DrawEditorHeaderLeft(drawRegions.TopLeft.SizeX);

        ImGui.SetCursorScreenPos(drawRegions.BotLeft.Pos);
        using (ImRaii.Child("RestrictionsBottomLeft", drawRegions.BotLeft.Size, false, WFlags.NoScrollbar))
            DrawEditorLeft(drawRegions.BotLeft.SizeX);

        ImGui.SetCursorScreenPos(drawRegions.TopRight.Pos);
        using (ImRaii.Child("RestrictionsTopRight", drawRegions.TopRight.Size))
            DrawEditorHeaderRight(drawRegions.TopRight.Size);

        ImGui.SetCursorScreenPos(drawRegions.BotRight.Pos);
        using (ImRaii.Child("RestrictionsBottomRight", drawRegions.BotRight.Size))
            DrawEditorRight(drawRegions.BotRight.SizeX);
    }


    private void DrawSelectedItemInfo(CkHeader.DrawRegion drawRegion, float rounding)
    {
        var wdl = ImGui.GetWindowDrawList();
        var height = ImGui.GetFrameHeightWithSpacing() + LociIcon.Size.Y;
        var region = new Vector2(drawRegion.Size.X, height);
        var notSelected = _selector.Selected is null;
        var isActive = !notSelected && _manager.IsItemApplied(_selector.Selected!.Identifier);
        var tooltip = notSelected ? "No item selected!" : isActive ? "Item is Active!" : "Double Click to begin editing!";

        using var c = CkRaii.ChildLabelCustomButton("SelItem", region, ImGui.GetFrameHeight(), LabelButton, BeginEdits, tooltip,
            DFlags.RoundCornersRight, LabelFlags.AddPaddingToHeight);

        var pos = ImGui.GetItemRectMin();
        var imgSize = new Vector2(c.InnerRegion.Y);
        var imgDrawPos = pos with { X = pos.X + c.InnerRegion.X - imgSize.X };
        // Draw the left items.
        if (_selector.Selected is not null)
            DrawSelectedInner(imgSize.X, isActive);

        // Draw the right image item.
        ImGui.GetWindowDrawList().AddRectFilled(imgDrawPos, imgDrawPos + imgSize, CkCol.CurvedHeaderFade.Uint(), rounding);
        ImGui.SetCursorScreenPos(imgDrawPos);
        if (_selector.Selected is not null)
        {
            _activeItemDrawer.DrawRestrictionImage(_selector.Selected!, imgSize.Y, rounding, false);
            if (!isActive && ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                _thumbnails.SetThumbnailSource(_selector.Selected!.Identifier, new Vector2(120), ImageDataType.Restrictions);
            CkGui.AttachTooltip("The Thumbnail for this item.--SEP--Double Click to change the image.");
            _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.SelectingThumbnails, WardrobeUI.LastPos, WardrobeUI.LastSize);
        }

        void LabelButton()
        {
            using (var c = CkRaii.Child("##RestrictionSelectorLabel", new Vector2(region.X * .6f, ImGui.GetFrameHeight())))
            {
                var imgSize = new Vector2(c.InnerRegion.Y);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetStyle().WindowPadding.X);
                ImUtf8.TextFrameAligned(_selector.Selected?.Label ?? "No Item Selected!");
                ImGui.SameLine(c.InnerRegion.X - imgSize.X * 1.5f);
                if (_selector.Selected is not null)
                {
                    (var image, var tooltip) = _selector.Selected?.Type switch
                    {
                        RestrictionType.Hypnotic => (CosmeticService.CoreTextures.Cache[CoreTexture.HypnoSpiral], "This is a Hypnotic Restriction!"),
                        RestrictionType.Blindfold => (CosmeticService.CoreTextures.Cache[CoreTexture.Blindfolded], "This is a Blindfold Restriction!"),
                        _ => (CosmeticService.CoreTextures.Cache[CoreTexture.Restrained], "This is a generic Restriction.")
                    };
                    ImGui.GetWindowDrawList().AddDalamudImage(image, ImGui.GetCursorScreenPos(), imgSize, tooltip);
                }
            }

            _guides.OpenTutorial(TutorialType.Restrictions, StepsRestrictions.EnteringEditor, WardrobeUI.LastPos, WardrobeUI.LastSize,
                _ => _manager.StartEditing(_selector.Selected!));
        }

        void BeginEdits(ImGuiMouseButton b)
        {
            if (b is ImGuiMouseButton.Left && !notSelected && !isActive)
                _manager.StartEditing(_selector.Selected!);
        }
    }

    private void DrawSelectedInner(float rightOffset, bool isActive)
    {
        using var innerGroup = ImRaii.Group();

        using (CkRaii.Group(CkCol.CurvedHeaderFade.Uint()))
        {
            CkGui.BoolIcon(_selector.Selected!.IsEnabled, false);
            CkGui.TextFrameAlignedInline($"Visuals  ");
        }

        if (!isActive && ImGui.IsItemHovered() && ImGui.IsItemClicked())
            _manager.ToggleVisibility(_selector.Selected!.Identifier);
        CkGui.AttachTooltip($"Visuals {(_selector.Selected!.IsEnabled ? "will" : "will not")} be applied.");

        // Next row we need to draw the Glamour Icon, Mod Icon, and hardcore Traits.
        if (ItemSvc.NothingItem(_selector.Selected!.Glamour.Slot).Id != _selector.Selected!.Glamour.GameItem.Id)
        {
            ImUtf8.SameLineInner();
            CkGui.FramedIconText(FAI.Vest);
            CkGui.AttachTooltip($"A --COL--{_selector.Selected!.Glamour.GameItem.Name}--COL-- is attached to the " +
                $"--COL--{_selector.Selected!.Label}--COL--.", color: ImGuiColors.ParsedGold);
        }

        if (_selector.Selected!.Mod.HasData)
        {
            ImUtf8.SameLineInner();
            CkGui.FramedIconText(FAI.FileDownload);
            CkGui.AttachTooltip($"Mod Preset ({_selector.Selected.Mod.Label}) is applied." +
                $"--SEP--Source Mod: {_selector.Selected!.Mod.Container.ModName}");
        }

        if (_selector.Selected!.Traits > 0)
        {
            ImUtf8.SameLineInner();
            _attributeDrawer.DrawTraitPreview(_selector.Selected!.Traits);
        }

        LociDrawer.DrawIcons(_selector.Selected!.LociData, ImGui.GetContentRegionAvail().X);
    }

    /// Stores the index of the first empty slot, provided the correct tutorial is running.
    private int _guideItemIndex = -1;

    private void DrawActiveItemInfo(Vector2 region)
    {
        using var child = CkRaii.Child("ActiveItems", region, wFlags: WFlags.NoScrollbar | WFlags.AlwaysUseWindowPadding);

        if (_manager.ServerRestrictionData is not { } activeSlots)
            return;

        var height = ImGui.GetContentRegionAvail().Y;
        var groupH = ImGui.GetFrameHeight() * 2 + ImGui.GetStyle().ItemSpacing.Y;
        var groupSpacing = (height - 5 * groupH) / 6;
        var currentStep = _guides.CurrentStep(TutorialType.Restrictions);

        foreach (var (data, index) in activeSlots.Restrictions.WithIndex())
        {
            // Spacing.
            ImGui.SetCursorPosY((groupH + groupSpacing) * index);

            // if no item is selected, display the unique 'Applier' group.
            if (data.Identifier == Guid.Empty)
            {
                // this shouldn't be able to happen, but in rare cases it can, so... inform the user if it did.
                if (data.IsLocked())
                    _activeItemDrawer.UnlockItemGroup(index, data, null, index == _guideItemIndex);
                else
                    _activeItemDrawer.ApplyItemGroup(index, data, index == _guideItemIndex);
                if (_guideItemIndex == -1 && currentStep >= (int)StepsRestrictions.Applying) _guideItemIndex = index;
                continue;
            }

            // Get the item if it exists, otherwise, null. (this is fine, it's only used to display the image, which has null checks.)
            _manager.ActiveItems.TryGetValue(index, out var item);

            // If the padlock is currently locked, show the 'Unlocking' group.
            if (data.IsLocked())
            {
                _activeItemDrawer.UnlockItemGroup(index, data, item, index == _guideItemIndex);
            }
            else
            {
                // Otherwise, show the 'Locking' group. Locking group can still change applied items.
                _activeItemDrawer.LockItemGroup(index, data, item, index == _guideItemIndex);
            }
        }

        // the selecting step cannot be successfully executed, skip it.
        if (_guideItemIndex == -1 && currentStep == (int)StepsRestrictions.Selecting)
            _guides.JumpToStep(TutorialType.Restrictions, StepsRestrictions.NoFreeSlots);

        _guideItemIndex = currentStep >= (int)StepsRestrictions.Applying ? _guideItemIndex : -1;
    }
}
