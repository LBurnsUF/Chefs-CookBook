using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using static CookBook.CraftPlanner;

namespace CookBook
{
    internal sealed partial class CraftUI
    {
        // per frame build time so opening stays smooth
        private const double BuildBudgetMs = 4.0;

        internal void PopulateRecipeList(IReadOnlyList<CraftableEntry> craftables)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!_skeletonBuilt || _recipeListContent == null || _runner == null) return;
            if (_activeBuildRoutine != null) _runner.StopCoroutine(_activeBuildRoutine);
            if (_cookbookRoot.activeInHierarchy) _activeBuildRoutine = _runner.StartCoroutine(PopulateRoutine(craftables, sw));
        }

        internal IEnumerator PopulateRoutine(IReadOnlyList<CraftableEntry> craftables, System.Diagnostics.Stopwatch sw)
        {
            var scrollRect = _recipeListContent.GetComponentInParent<ScrollRect>();

            bool hasItems = _liveRows.Count > 0;
            float previousScrollPos = (scrollRect != null && hasItems) ? scrollRect.verticalNormalizedPosition : 1f;

            if (_selectionReticle != null)
            {
                _selectionReticle.SetParent(_cookbookRoot.transform, false);
                _selectionReticle.gameObject.SetActive(false);
            }

            // half built paths belong to rows about to change
            if (_activeDropdownRoutine != null)
            {
                _runner.StopCoroutine(_activeDropdownRoutine);
                _activeDropdownRoutine = null;
            }

            if (_sharedDropdown != null)
            {
                _sharedDropdown.transform.SetParent(_cookbookRoot.transform, false);
                _sharedDropdown.gameObject.SetActive(false);
                _cachedDropdownOwner = null;
                _sharedDropdown.CurrentOwner = null;
            }

            // kept out of the reused rows
            if (_emptyRow != null)
            {
                _emptyRow.transform.SetParent(_cookbookRoot.transform, false);
                _emptyRow.gameObject.SetActive(false);
            }

            CraftableEntry previousEntry = null;
            RecipeChain chainToRestoreHover = null;
            // collapsing the open row below clears the selection
            RecipeChain chainToRestoreSelection = _selectedChainData;

            if (_openRow != null)
            {
                previousEntry = _openRow.Entry;
                CollapseRow(_openRow);
            }

            if (_currentHoveredPath != null) chainToRestoreHover = _currentHoveredPath.Chain;

            _openRow = null;
            _selectedAnchor = null;
            _currentHoveredPath = null;

            // let the caller store the routine handle first
            yield return null;

            // ---------------- Rebind rows ----------------
            // every row back to the pool, the window binds what it needs
            foreach (var row in _liveRows) ReleaseRow(row);
            _liveRows.Clear();

            RecipeFilter.FilterEntries(craftables, _searchInputField ? _searchInputField.text : null, _category, _shownEntries, !_cutDown);
            RefreshEmptyRow();
            LayOutWindow();

            LayoutRebuilder.ForceRebuildLayoutImmediate(_recipeListContent);
            PixelSnap(_recipeListContent);

            // closed mid build, stay collapsed
            int restoreIndex = previousEntry != null && _currentController != null ? _shownEntries.FindIndex(e => AreEntriesSame(previousEntry, e)) : -1;
            if (restoreIndex >= 0)
            {
                var rowToRestore = LiveRowFor(restoreIndex);
                ToggleRecipeRow(rowToRestore);

                // paths build over frames
                while (_activeDropdownRoutine != null)
                {
                    yield return null;
                }

                if (_sharedDropdown != null && _sharedDropdown.CurrentOwner == rowToRestore)
                {
                    bool lookingForSelection = chainToRestoreSelection != null;
                    bool lookingForHover = chainToRestoreHover != null;
                    foreach (Transform child in _sharedDropdown.View.Content)
                    {
                        if (!lookingForSelection && !lookingForHover) break;
                        if (!child.gameObject.activeSelf) continue;
                        var pathRuntime = child.GetComponent<PathRowRuntime>();
                        if (pathRuntime == null) continue;

                        if (lookingForSelection && AreChainsSame(pathRuntime.Chain, chainToRestoreSelection))
                        {
                            OnPathSelected(pathRuntime);
                            lookingForSelection = false;
                        }

                        if (lookingForHover && AreChainsSame(pathRuntime.Chain, chainToRestoreHover))
                        {
                            _currentHoveredPath = pathRuntime;
                            AttachReticleTo(pathRuntime.View.VisualRect);
                            lookingForHover = false;
                        }
                    }
                }
            }
            else DeselectCurrentPath();

            if (scrollRect != null)
            {
                scrollRect.verticalNormalizedPosition = previousScrollPos;
            }

            _activeBuildRoutine = null;
            RebuildNavigation();

            sw.Stop();
            _log.LogInfo($"CraftUI: PopulateRecipeList completed in {sw.ElapsedMilliseconds}ms, {_shownEntries.Count} entries, {_liveRows.Count} rows");
        }

        // only rows around the view exist, gaps stand in for the rest
        internal void LayOutWindow()
        {
            if (!_recipeListContent || _recipeRowTemplate == null) return;

            var scroll = _recipeListContent.GetComponentInParent<ScrollRect>(true);
            var viewport = scroll.viewport ? scroll.viewport : (RectTransform)scroll.transform;
            float rowHeight = _recipeRowTemplate.GetComponent<RecipeRowRuntime>().CollapsedHeight;
            int count = _shownEntries.Count;
            int open = _openRow ? _shownEntries.IndexOf(_openRow.Entry) : -1;
            float extra = open >= 0 ? _openRow.View.RowLayoutElement.preferredHeight - rowHeight : 0f;

            // a spare row past each edge for the gamepad to step onto
            int size = Mathf.CeilToInt(viewport.rect.height / rowHeight) + 2;
            int top = RowAtOffset(scroll.content.anchoredPosition.y, rowHeight, open, extra);
            int first = Mathf.Clamp(top - 1, 0, Mathf.Max(0, count - size));
            int last = Mathf.Min(count, first + size) - 1;

            // rows already on an entry keep it, leftovers go back to the pool
            _rowScratch.Clear();
            _rowScratch.AddRange(_liveRows);
            _liveRows.Clear();

            int sibling = 0, placed = 0, gap = 0;

            void PlaceGap(int rows)
            {
                if (gap == _listGaps.Count) _listGaps.Add(CreateInternal("ListGap", _recipeListContent, typeof(RectTransform), typeof(LayoutElement)).GetComponent<LayoutElement>());
                var spacer = _listGaps[gap++];
                spacer.preferredHeight = rows * rowHeight;
                spacer.gameObject.SetActive(true);
                spacer.transform.SetSiblingIndex(sibling++);
            }

            void PlaceRow(int index)
            {
                if (index > placed) PlaceGap(index - placed);
                var row = TakeRow(_shownEntries[index]);
                row.transform.SetSiblingIndex(sibling++);
                // the CHEF list leads with your pins, tinted apart
                SetPinnedFill(row.View, !_cutDown && ObjectiveTracker.IsPinned(row.Entry.ResultIndex));
                _liveRows.Add(row);
                placed = index + 1;
            }

            // the open row stays alive off the window, its paths keep their selection
            if (open >= 0 && open < first) PlaceRow(open);
            for (int i = first; i <= last; i++) PlaceRow(i);
            if (open > last) PlaceRow(open);
            if (count > placed) PlaceGap(count - placed);

            foreach (var row in _rowScratch) ReleaseRow(row);
            _rowScratch.Clear();
            for (; gap < _listGaps.Count; gap++) _listGaps[gap].gameObject.SetActive(false);
        }

        // row at the top of the view, the open row's paths count toward it
        private static int RowAtOffset(float offset, float rowHeight, int open, float extra)
        {
            int row = Mathf.FloorToInt((offset + 0.5f) / rowHeight);
            if (open >= 0 && row > open) row = Mathf.Max(open, Mathf.FloorToInt((offset + 0.5f - extra) / rowHeight));
            return row;
        }

        private RecipeRowRuntime TakeRow(CraftableEntry entry)
        {
            for (int i = 0; i < _rowScratch.Count; i++)
            {
                if (_rowScratch[i].Entry != entry) continue;
                var kept = _rowScratch[i];
                _rowScratch.RemoveAt(i);
                return kept;
            }
            return AcquireRow(entry);
        }

        // the live row for index, bound from the pool when it's off the window
        private RecipeRowRuntime LiveRowFor(int index)
        {
            var entry = _shownEntries[index];
            foreach (var row in _liveRows) if (row.Entry == entry) return row;

            var bound = AcquireRow(entry);
            _liveRows.Add(bound);
            return bound;
        }

        private RecipeRowRuntime AcquireRow(CraftableEntry entry)
        {
            var row = _freeRows.Count > 0 ? _freeRows.Pop() : CreateRecipeRow(_recipeListContent);
            row.gameObject.SetActive(true);
            BindRecipeRow(row, entry);
            return row;
        }

        // back to the pool, the pin and cached paths belong to the old entry
        private void ReleaseRow(RecipeRowRuntime row)
        {
            if (row == _pinRow) DetachPinButton();
            if (_cachedDropdownOwner == row) _cachedDropdownOwner = null;

            row.gameObject.SetActive(false);
            _freeRows.Push(row);
        }

        // the window follows the scroll
        private void OnListScrolled()
        {
            LayOutWindow();
            RebuildNavigation();
        }

        internal void PopulateDropdown(RectTransform contentRoot, RecipeRowRuntime owner)
        {
            if (_runner == null || !_cookbookRoot.activeInHierarchy) return;

            bool isSameOwner = _cachedDropdownOwner == owner;
            bool hasContent = contentRoot.childCount > 0;

            if (isSameOwner && hasContent) return;
            if (_activeDropdownRoutine != null) _runner.StopCoroutine(_activeDropdownRoutine);

            _cachedDropdownOwner = null;
            _activeDropdownRoutine = _runner.StartCoroutine(PopulateDropdownRoutine(contentRoot, owner));
        }

        internal IEnumerator PopulateDropdownRoutine(RectTransform contentRoot, RecipeRowRuntime owner)
        {
            // hidden first so layout skips them this frame, rebound below, leftovers stay hidden
            for (int i = contentRoot.childCount - 1; i >= 0; i--) contentRoot.GetChild(i).gameObject.SetActive(false);

            // let the caller store the routine handle first
            yield return null;

            if (owner.Entry == null || owner.Entry.Chains == null)
            {
                _activeDropdownRoutine = null;
                yield break;
            }

            var frame = System.Diagnostics.Stopwatch.StartNew();
            int used = 0;

            if (owner.Entry.ProgressRecipe != null) BindProgressRow(contentRoot, used++, owner);

            foreach (var chain in owner.Entry.Chains)
            {
                BindPathRow(contentRoot, used++, chain, owner);

                if (frame.Elapsed.TotalMilliseconds > BuildBudgetMs)
                {
                    yield return null;
                    frame.Restart();
                }
            }

            _cachedDropdownOwner = owner;
            _activeDropdownRoutine = null;
            RebuildNavigation();
        }
    }
}
