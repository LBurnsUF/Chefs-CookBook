using RoR2;
using RoR2.UI;
using System.Collections;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CookBook
{
    internal sealed partial class CraftUI
    {
        internal static readonly CraftUI Scoreboard = new() { _cutDown = true };

        // RoR2/DLC3/MealPrep/MealPrepPickerPanel.prefab, the wok panel, for vanilla art off the CHEF
        private static readonly AssetReferenceGameObject WokPanelRef = new AssetReferenceGameObject("f503de92590d0ee40bae54e7a7d969c8");
        private static CraftingPanel _wokPanel;

        private const float ListBottomMargin = 10f; // panel prefab bottom padding
        private const float RefreshDelay = 1f; // seconds after the last pickup
        private const float SearchGap = 8f; // between search and ALL

        internal bool _cutDown;
        private ScoreboardStrip _expandedStrip;
        private CharacterMaster _filledMaster;
        private GameObject _inspectPanel;
        private RectTransform _spacer;
        private Coroutine _refreshRoutine;
        private bool _paused;
        private ButtonParts _pinButton;
        private RecipeRowRuntime _pinRow;
        private static bool _warmed;

        internal static void InitScoreboard()
        {
            ScoreboardController.onScoreboardOpen += OnScoreboardOpen;
            HUD.onHudTargetChangedGlobal += Scoreboard.Prefetch;
            Inventory.onInventoryChangedGlobal += Scoreboard.OnInventoryChanged;
        }

        internal static void ShutdownScoreboard()
        {
            ScoreboardController.onScoreboardOpen -= OnScoreboardOpen;
            HUD.onHudTargetChangedGlobal -= Scoreboard.Prefetch;
            Inventory.onInventoryChangedGlobal -= Scoreboard.OnInventoryChanged;
            Scoreboard.Collapse();
            Scoreboard.Shutdown();
        }

        // strips are pooled, hook each once
        private static void OnScoreboardOpen()
        {
            // CookBook serves the first local player, splitscreen others keep vanilla
            var hud = GetFirstUserHud();
            var controller = hud && hud.scoreboardPanel ? hud.scoreboardPanel.GetComponent<ScoreboardController>() : null;
            if (!controller) return;
            if (!controller.GetComponent<ScoreboardCloseHook>())
            {
                controller.gameObject.AddComponent<ScoreboardCloseHook>();
                InstallStripGamepad(controller);
            }

            foreach (var strip in controller.container.GetComponentsInChildren<ScoreboardStrip>(true))
            {
                if (strip.GetComponent<ScoreboardStripHook>()) continue;
                strip.gameObject.AddComponent<ScoreboardStripHook>().Strip = strip;
            }

            Scoreboard.Prefetch(hud);
        }

        // RB on a strip opens its list, same button that moves into CookBook at the CHEF
        private static void InstallStripGamepad(ScoreboardController controller)
        {
            var ev = controller.gameObject.AddComponent<HGGamepadInputEvent>();
            ev.actionName = "UITabRight";
            ev.actionEvent = new UnityEvent();
            ev.actionEvent.AddListener(() => Scoreboard.OpenSelectedStrip(controller));
            ev.enabledObjectsIfActive = System.Array.Empty<GameObject>();
            ev.requiredTopLayer = controller.GetComponent<UILayerKey>();
        }

        // the strip the gamepad is on, its list opens and takes focus
        private void OpenSelectedStrip(ScoreboardController controller)
        {
            if (!CookBook.EnableScoreboardViewer.Value) return;
            var es = controller.GetComponent<MPEventSystemLocator>().eventSystem;
            var selected = es ? es.currentSelectedGameObject : null;
            var strip = selected ? selected.GetComponentInParent<ScoreboardStrip>() : null;
            if (!strip || strip == _expandedStrip) return;

            ToggleStrip(strip);
            if (_expandedStrip == strip) FocusCookBook();
        }

        // built with the HUD and left off, opening a strip fills it
        private void Prefetch(HUD hud)
        {
            if (hud != GetFirstUserHud()) return;
            EnsureBuilt(hud);

            // the first compute is cold, take it once while you spawn in
            var local = LocalUserManager.GetFirstLocalUser()?.cachedMaster;
            if (_warmed || !local) return;
            RecipeViewer.Compute(local, out _);
            _warmed = true;
        }

        // pickups refresh the open list, once they settle
        private void OnInventoryChanged(Inventory inv)
        {
            if (!_expandedStrip || !_filledMaster || inv != _filledMaster.inventory) return;
            if (_refreshRoutine != null) _runner.StopCoroutine(_refreshRoutine);
            _refreshRoutine = _runner.StartCoroutine(RefreshAfterDelay());
        }

        private IEnumerator RefreshAfterDelay()
        {
            yield return new WaitForSecondsRealtime(RefreshDelay);
            _refreshRoutine = null;
            Fill(_filledMaster);
        }

        internal void ToggleStrip(ScoreboardStrip strip)
        {
            if (!CookBook.EnableScoreboardViewer.Value) return;
            bool same = _expandedStrip == strip;
            Collapse();
            if (!same) Expand(strip);
        }

        private void Expand(ScoreboardStrip strip)
        {
            var inv = strip.keyItemIcon ? strip.keyItemIcon.targetInventory : null;
            var master = inv ? inv.GetComponent<CharacterMaster>() : null;
            var hud = strip.GetComponentInParent<HUD>();
            if (!master || !EnsureBuilt(hud)) return;

            // the inspect panel's space goes to the list
            var container = (RectTransform)strip.transform.parent.parent;
            _inspectPanel = container.Find("InspectPanel")?.gameObject;
            if (_inspectPanel) _inspectPanel.SetActive(false);
            LayoutRebuilder.ForceRebuildLayoutImmediate(container);

            float used = 0f;
            foreach (RectTransform child in container)
            {
                if (child.gameObject.activeSelf) used += LayoutUtility.GetPreferredHeight(child);
            }
            float height = FitRows(RoundToEven(container.rect.height - used));

            // pushes the strips below down, the panel sits over it
            if (!_spacer) _spacer = CreateInternal("CookBookSpacer", strip.transform.parent, typeof(RectTransform));
            _spacer.SetSiblingIndex(strip.transform.GetSiblingIndex() + 1);
            _spacer.sizeDelta = new Vector2(_spacer.sizeDelta.x, height);
            _spacer.gameObject.SetActive(true);
            LayoutRebuilder.ForceRebuildLayoutImmediate(container);

            Show(height);
            _expandedStrip = strip;

            // clicked in, stays up after TAB is let go, next TAB closes it
            hud.shouldForceScoreboardToggle = true;

            // computed on open, nothing runs while it's closed
            Fill(master);

            SetSoloPause(true);
        }

        internal void Collapse()
        {
            _expandedStrip = null;
            _refreshRoutine = null;
            // TAB closing with no list open has nothing to reset
            if (_cookbookRoot != null && _cookbookRoot.activeSelf) Hide();
            if (_spacer) _spacer.gameObject.SetActive(false);

            if (_inspectPanel) _inspectPanel.SetActive(true);
            _inspectPanel = null;

            SetSoloPause(false);
        }

        // one per HUD, a new stage builds a new one
        private bool EnsureBuilt(HUD hud)
        {
            if (!hud || !hud.scoreboardPanel || !UIBundle.EnsureLoaded() || !LoadWokPanel()) return false;
            if (_cookbookRoot != null && _cookbookRoot.transform.parent == hud.mainContainer.transform) return true;

            DestroyPanel();
            _filledMaster = null;
            _refreshRoutine = null;
            BuildScoreboardPanel(hud);
            Hide();
            return true;
        }

        private void Fill(CharacterMaster master)
        {
            if (!master) return;

            _filledMaster = master;
            var craftables = RecipeViewer.Compute(master, out var snap);
            CraftablesForUIChanged(craftables, snap);
        }

        private static bool LoadWokPanel()
        {
            if (_wokPanel) return true;

            var prefab = WokPanelRef.LoadAssetAsync().WaitForCompletion();
            _wokPanel = prefab ? prefab.GetComponent<CraftingPanel>() : null;
            if (!_wokPanel) _log.LogError("CraftUI: no CraftingPanel on the wok panel prefab, scoreboard list disabled.");
            return _wokPanel;
        }

        // same build as the CHEF panel, outside the scoreboard so TAB never wakes the rows
        private void BuildScoreboardPanel(HUD hud)
        {
            // live strips only exist once TAB is held, their prefab has the art
            var controller = hud.scoreboardPanel.GetComponent<ScoreboardController>();
            var strip = controller && controller.stripPrefab ? controller.stripPrefab.GetComponent<ScoreboardStrip>() : null;

            _cookbookRoot = CreateUIObject("CookBookScoreboardPanel", typeof(RectTransform), typeof(MPEventSystemProvider), typeof(CraftUIRunner), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image), typeof(CanvasGroup), typeof(ScoreboardPanelFollow));

            // same backdrop as the strip above it
            var stripBgTr = strip ? strip.transform.Find("LongBackground") : null;
            var stripBg = stripBgTr ? stripBgTr.GetComponent<Image>() : null;
            var bg = _cookbookRoot.GetComponent<Image>();
            if (stripBg)
            {
                bg.sprite = stripBg.sprite;
                bg.type = stripBg.type;
                bg.color = stripBg.color;
            }
            else bg.enabled = false;

            _eventSystemProvider = _cookbookRoot.GetComponent<MPEventSystemProvider>();
            _runner = _cookbookRoot.GetComponent<CraftUIRunner>();
            _cookbookRoot.GetComponent<Canvas>().pixelPerfect = true;

            // last in the HUD so it draws over the scoreboard, the follow places it
            RectTransform cbRT = _cookbookRoot.GetComponent<RectTransform>();
            cbRT.SetParent(hud.mainContainer.transform, false);
            cbRT.SetAsLastSibling();
            cbRT.anchorMin = new Vector2(0.5f, 0.5f);
            cbRT.anchorMax = new Vector2(0.5f, 0.5f);
            cbRT.pivot = Vector2.zero;
            cbRT.sizeDelta = new Vector2(UIBundleInfo.PanelWidth, UIBundleInfo.PanelHeight);

            // path rows size off the authored height, not the list's
            _panelHeight = UIBundleInfo.PanelHeight;

            AcquireTemplates(_wokPanel, cbRT);

            // no crafting here, the list takes the footer's room
            var view = _cookbookRoot.GetComponentInChildren<PanelView>(true);
            view.CraftSlot.parent.gameObject.SetActive(false);

            // tapered streaks don't fit the scoreboard, row dividers stay
            view.transform.Find("BorderGroup_Tapered")?.gameObject.SetActive(false);
            view.transform.Find("SearchBarContainer/BorderGroup_Tapered")?.gameObject.SetActive(false);

            // plain fill reads bare on the backdrop, use the strip's item slot
            var slotBg = strip && strip.itemInventoryDisplay ? strip.itemInventoryDisplay.GetComponent<Image>() : null;
            var searchBg = view.SearchInput.GetComponent<Image>();
            if (slotBg && searchBg)
            {
                searchBg.sprite = slotBg.sprite;
                searchBg.type = slotBg.type;
                searchBg.color = slotBg.color;
            }

            // search runs up to ALL, no gap between them
            var searchRT = (RectTransform)view.SearchInput.transform;
            searchRT.anchorMax = new Vector2(view.CategorySlot.anchorMin.x, searchRT.anchorMax.y);
            searchRT.offsetMax = new Vector2(-SearchGap, searchRT.offsetMax.y);

            // inside the backdrop's border, same padding as the strip's contents
            var stripPad = stripBgTr ? stripBgTr.GetComponent<HorizontalLayoutGroup>() : null;
            if (stripPad)
            {
                var panelRT = (RectTransform)view.transform;
                panelRT.offsetMin = new Vector2(stripPad.padding.left, panelRT.offsetMin.y);
                panelRT.offsetMax = new Vector2(-stripPad.padding.right, panelRT.offsetMax.y);
            }

            // same layer the strip buttons answer to
            _vanillaTopLayer = hud.scoreboardPanel.GetComponent<UILayerKey>();
            BindTopLayer(_vanillaTopLayer, true);
        }

        // over the spacer, at the space left
        private void Show(float height)
        {
            var follow = _cookbookRoot.GetComponent<ScoreboardPanelFollow>();
            follow.Target = _spacer;
            follow.Sync();

            var listRT = (RectTransform)_recipeListContent.GetComponentInParent<ScrollRect>(true).transform;
            listRT.sizeDelta = new Vector2(listRT.sizeDelta.x, height + listRT.anchoredPosition.y - ListBottomMargin);

            // the window size follows the list height
            LayOutWindow();
            RebuildNavigation();

            var vanillaProvider = _cookbookRoot.transform.parent.GetComponentInParent<MPEventSystemProvider>();
            _eventSystemProvider.eventSystem = vanillaProvider ? vanillaProvider.resolvedEventSystem : null;

            SetShown(true);
        }

        private void Hide()
        {
            ResetPanelState();
            SetShown(false);
        }

        // off while closed so its rows cost nothing, the group also hides the vanilla button clones
        private void SetShown(bool shown)
        {
            _cookbookRoot.SetActive(shown);
            var group = _cookbookRoot.GetComponent<CanvasGroup>();
            group.alpha = shown ? 1f : 0f;
            group.interactable = shown;
            group.blocksRaycasts = shown;
            _cookbookRoot.GetComponent<Canvas>().enabled = shown;
            _cookbookRoot.GetComponent<GraphicRaycaster>().enabled = shown;
            foreach (var ev in _cookbookRoot.GetComponents<HGGamepadInputEvent>()) ev.enabled = shown;
        }

        // whole rows only, the leftover goes back to the scoreboard
        private float FitRows(float height)
        {
            var listRT = (RectTransform)_recipeListContent.GetComponentInParent<ScrollRect>(true).transform;
            var pad = _recipeListContent.GetComponent<VerticalLayoutGroup>().padding;
            float rowHeight = _recipeRowTemplate.GetComponent<RecipeRowRuntime>().CollapsedHeight;

            float listTop = -listRT.anchoredPosition.y;
            int rows = Mathf.Max(1, Mathf.FloorToInt((height - listTop - ListBottomMargin - pad.vertical) / rowHeight));
            return listTop + rows * rowHeight + pad.vertical + ListBottomMargin;
        }

        private static HUD GetFirstUserHud()
        {
            var user = LocalUserManager.GetFirstLocalUser();
            foreach (var hud in HUD.readOnlyInstanceList) if (hud.localUserViewer == user) return hud;
            return null;
        }

        private bool ViewingSelf => _filledMaster && _filledMaster == LocalUserManager.GetFirstLocalUser()?.cachedMaster;

        // rides the hovered row, top of the meta column
        private void AttachPinButton(RecipeRowRuntime runtime)
        {
            if (!_pinButton.Button) return;
            DetachPinButton();
            _pinRow = runtime;

            var rt = (RectTransform)_pinButton.Button.transform;
            rt.SetParent(runtime.View.PinSlot, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            if (!_cutDown) _pinButton.Label.text = "Unpin";
            else _pinButton.Label.text = ViewingSelf ? (ObjectiveTracker.IsPinned(runtime.Entry.ResultIndex) ? "Unpin" : "Pin") : "Ask";
            rt.gameObject.SetActive(true);
        }

        // off its row
        private void DetachPinButton()
        {
            if (_pinRow && _pinButton.Button)
            {
                _pinButton.Button.transform.SetParent(_cookbookRoot.transform, false);
                _pinButton.Button.gameObject.SetActive(false);
            }
            _pinRow = null;
        }

        // your pins go to objectives, an ally's become a request to them
        private void OnPinClicked()
        {
            var entry = _pinRow ? _pinRow.Entry : null;
            if (entry == null) return;

            // the CHEF list only unpins, the row drops back to its usual place
            if (!_cutDown)
            {
                ObjectiveTracker.TogglePin(entry);
                DetachPinButton();
                RefreshUIVisibility();
                return;
            }
            if (!_filledMaster) return;

            if (ViewingSelf)
            {
                ObjectiveTracker.TogglePin(entry);
                _pinButton.Label.text = ObjectiveTracker.IsPinned(entry.ResultIndex) ? "Unpin" : "Pin";
                return;
            }

            var target = _filledMaster.playerCharacterMasterController ? _filledMaster.playerCharacterMasterController.networkUser : null;
            if (!target) return;

            ChatNetworkHandler.SendObjectiveRequest(target, "CRAFT", entry.ResultIndex, 1);
            _pinButton.Label.text = "Asked";
        }

        // solo only, a shared run keeps going
        private void SetSoloPause(bool pause)
        {
            if (pause == _paused) return;
            if (pause && !RoR2Application.isInSinglePlayer) return;
            if (!PauseStopController.instance) return;

            PauseStopController.instance.Pause(pause);
            _paused = pause;
        }
    }
}
