using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using AppManager;

namespace AppManager.Controls
{
    /// <summary>
    /// 资源分类的第二级内嵌侧边栏：集合列表（固定「全部」+ 自定义集合 + 底部「新建集合」）。
    /// 单击选中集合（由外部决定展示信息页或内容），双击直接进入；自定义集合可右键编辑/删除，
    /// 并作为网格条目拖出与外部文件拖入的投放目标。封面位图由外部注入，所有权转移给本控件。
    /// </summary>
    public class CollectionSidebar : ScrollableControl
    {
        /// <summary>集合条目数据（含封面位图，所有权归本控件）。</summary>
        public class Item
        {
            public string Key = string.Empty;       // 集合键；空串表示「全部」
            public string Name = string.Empty;
            public Bitmap Cover;                    // 可为 null：绘制占位图形
            public bool IsAll;                      // 固定「全部」项
            public int Depth;                       // 树形缩进层级；「全部」为 0
            public string Path = string.Empty;      // 完整可读路径，供辅助信息/菜单复用
            public string ParentKey = string.Empty; // 直接父集合键；根集合为空
            public bool HasChildren;
            public bool Expanded;
        }

        /// <summary>侧边栏固定宽度（外部布局按此预留）。</summary>
        public const int PreferredWidth = 176;
        public const int CollapsedWidth = 44;
        /// <summary>集合封面缩略图边长（外部构建封面位图时按此尺寸）。</summary>
        public const int ThumbSize = 26;

        private int HeaderH { get { return Dpi(36); } }   // 与列表表头/左侧分类行同高，三栏文字中心对齐
        private int RowH { get { return Dpi(38); } }
        private int ItemH { get { return Dpi(36); } }
        private int PadX { get { return Dpi(10); } }
        private int FooterH { get { return Dpi(44); } }
        private int CoverGap { get { return Dpi(8); } }
        private int Radius { get { return Dpi(Theme.RadiusControl); } }
        private int ScrollBarW { get { return Dpi(4); } }
        private int ScrollHitW { get { return Dpi(12); } }

        private int Dpi(int value)
        {
            return DpiHelper.Scale(value, DpiHelper.ForControl(this));
        }

        private readonly List<Item> items = new List<Item>();
        private string activeKey = string.Empty;
        private int hoverIndex = -1;
        private Point? rowPointer;
        private bool hoverFooter;
        private bool pressedFooter;             // 底部「新建集合」按下
        private bool pressedCollapse;           // 折叠按钮按下
        private int scrollOffset;
        private bool scrollbarHot;
        private bool scrollDragging;
        private int scrollGrabDy;
        private int externalDragIndex = -1;    // 主内容区拖动时的投放高亮行
        private bool collapsed;
        private bool hoverCollapse;
        private bool createSubfolder;
        private int arrowHoverIndex = -1;
        private int lastArrowToggleTick;
        private int lastArrowToggleIndex = -1;
        private bool internalDragPending;
        private bool internalDragging;
        private bool suppressClick;
        private bool handlingMouseUp;
        private string internalDragSourceKey = string.Empty;
        private Point internalDragStart;
        private CollectionMoveKind internalDropKind;
        private string internalDropTargetKey = string.Empty;
        private DragDropEffects internalDropEffect = DragDropEffects.None;
        private bool internalDropHasTarget;
        private readonly System.Windows.Forms.Timer internalDragTimer;

        private readonly SolidBrush activeBrush = new SolidBrush(Theme.NavSelected);
        private readonly SolidBrush hoverBrush = new SolidBrush(Theme.NavHover);
        private readonly SolidBrush cardBrush = new SolidBrush(Theme.Card);
        private readonly SolidBrush textBrush = new SolidBrush(Theme.TextPrimary);
        private readonly SolidBrush accentBrush = new SolidBrush(Theme.AccentText);
        private readonly SolidBrush subBrush = new SolidBrush(Theme.TextSecondary);
        private readonly SolidBrush chipBrush = new SolidBrush(Theme.ChipBg);
        private readonly Pen dropPen = new Pen(Theme.Accent, 2f);
        private readonly Pen placeholderPen = new Pen(Theme.TextSecondary, 1.2f);

        /// <summary>单击集合：选中（参数为集合键，空串表示「全部」）。</summary>
        public event Action<string> ItemSelected;
        /// <summary>双击集合：直接进入内容（参数为集合键，空串表示「全部」）。</summary>
        public event Action<string> ItemActivated;
        /// <summary>右键自定义集合：编辑/删除菜单（集合键 + 屏幕坐标）。</summary>
        public event Action<string, Point> ContextRequested;
        /// <summary>展开/收起树节点：集合键 + 目标展开状态。</summary>
        public event Action<string, bool> ToggleRequested;
        /// <summary>点击底部「+ 新建集合」。</summary>
        public event Action CreateRequested;
        /// <summary>集合行的外部拖放：统一计算效果，drop=true 时接收文件。</summary>
        public Func<string, DragEventArgs, bool, DragDropEffects> ExternalDrop;
        /// <summary>集合内部拖动的落点反馈；必须在松手前重新调用，不能复用悬停结果。</summary>
        public Func<CollectionMoveRequest, DragDropEffects> MoveFeedback;
        /// <summary>集合内部拖动落点确认；参数包含源键、目标键与落点语义。</summary>
        public event Action<CollectionMoveRequest> MoveRequested;
        /// <summary>集合栏收起或展开后触发，供主窗体重新布局。</summary>
        public event Action CollapsedChanged;

        public bool Collapsed { get { return collapsed; } }
        public int CurrentWidth { get { return collapsed ? CollapsedWidth : PreferredWidth; } }
        public bool IsInternalDragActive { get { return internalDragPending || internalDragging; } }

        public CollectionSidebar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);    // 点击侧栏后可键盘导航
            TabStop = false;                             // 不参与 Tab 顺序，避免抢网格焦点
            BackColor = Theme.SidebarSubBg;
            AutoScroll = false;
            AllowDrop = true;
            internalDragTimer = new System.Windows.Forms.Timer { Interval = 50 };
            internalDragTimer.Tick += delegate { AutoScrollInternalDrag(); };
        }

        // ===== 数据注入（位图所有权随之转移） =====

        /// <summary>设置集合列表；旧封面位图由本控件释放。</summary>
        public void SetItems(List<Item> list)
        {
            SetItems(list, null, null);
        }

        /// <summary>设置集合列表并保留指定键的旧封面（避免编辑中当前集合封面被释放重建）。</summary>
        public void SetItems(List<Item> list, string preserveCoverKey)
        {
            SetItems(list, preserveCoverKey, null);
        }

        /// <summary>设置集合列表；keyMap 用于移动后同步滚动锚点、保留封面与拖动源键。</summary>
        public void SetItems(List<Item> list, string preserveCoverKey, Dictionary<string, string> keyMap)
        {
            string anchorKey = null;
            int anchorOffset = 0;
            List<string> anchorChain = null;
            CaptureScrollAnchor(out anchorKey, out anchorOffset, out anchorChain);
            anchorKey = MapCollectionKey(anchorKey, keyMap);
            if (anchorChain != null)
                for (int i = 0; i < anchorChain.Count; i++)
                    anchorChain[i] = MapCollectionKey(anchorChain[i], keyMap);
            string mappedPreserveKey = MapCollectionKey(preserveCoverKey, keyMap);
            Bitmap preserved = null;
            if (!string.IsNullOrEmpty(preserveCoverKey))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    Item it = items[i];
                    if (it.Key == preserveCoverKey && it.Cover != null)
                    {
                        preserved = it.Cover;
                        it.Cover = null;   // 摘出，避免被下方 DisposeCovers 释放
                        break;
                    }
                }
            }
            DisposeCovers();
            items.Clear();
            if (list != null)
            {
                items.AddRange(list);
                if (preserved != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (items[i].Key == mappedPreserveKey && items[i].Cover == null)
                        {
                            items[i].Cover = preserved;
                            preserved = null;
                            break;
                        }
                    }
                    if (preserved != null) preserved.Dispose();   // 列表中已无该键，避免泄漏
                }
            }
            externalDragIndex = -1;
            hoverIndex = -1;
            arrowHoverIndex = -1;
            if (internalDragPending || internalDragging)
            {
                string mappedSource = MapCollectionKey(internalDragSourceKey, keyMap);
                if (IndexOfKey(mappedSource) < 0) CancelInternalDrag();
                else internalDragSourceKey = mappedSource;
            }
            RestoreScrollAnchor(anchorKey, anchorOffset, anchorChain);
            SyncRowHover();
            Invalidate();
        }

        private static string MapCollectionKey(string key, Dictionary<string, string> keyMap)
        {
            if (key == null || keyMap == null) return key;
            string mapped;
            return keyMap.TryGetValue(key, out mapped) ? mapped : key;
        }

        /// <summary>设置选中集合键（空串 = 「全部」）。</summary>
        public void SetActive(string key)
        {
            activeKey = key ?? string.Empty;
            Invalidate();
        }

        /// <summary>底栏新建入口是否针对当前文件夹；仅影响文案，创建目标由主窗体按有效上下文决定。</summary>
        public void SetCreateSubfolder(bool value)
        {
            if (createSubfolder == value) return;
            createSubfolder = value;
            Invalidate();
        }

        /// <summary>显式导航后把指定集合滚入可视区；后台刷新不得调用，以免抢用户滚动位置。</summary>
        public void ScrollToKey(string key)
        {
            int index = IndexOfKey(key);
            if (index < 0 || ViewportHeight <= 0) return;
            EnsureVisible(index);
        }

        /// <summary>当前列表滚动偏移；供显式操作失败后恢复原位置。</summary>
        internal int ScrollOffset { get { return scrollOffset; } }

        /// <summary>恢复列表滚动偏移；越界时自动收敛到有效范围。</summary>
        internal void SetScrollOffset(int offset)
        {
            SetScroll(offset);
        }

        private int IndexOfKey(string key)
        {
            key = key ?? string.Empty;
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (key.Length == 0 ? item.IsAll : string.Equals(item.Key, key, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        private void CaptureScrollAnchor(out string key, out int offset, out List<string> chain)
        {
            key = null;
            offset = 0;
            chain = null;
            if (items.Count == 0 || ViewportHeight <= 0) return;
            int index = Math.Max(0, Math.Min(items.Count - 1, scrollOffset / RowH));
            key = items[index].Key;
            offset = scrollOffset - index * RowH;
            chain = new List<string>();
            Item current = items[index];
            for (int guard = 0; current != null && guard < 64; guard++)
            {
                chain.Add(current.Key);
                if (current.IsAll || string.IsNullOrEmpty(current.ParentKey)) break;
                int parentIndex = IndexOfKey(current.ParentKey);
                current = parentIndex < 0 ? null : items[parentIndex];
            }
            if (chain.Count == 0 || chain[chain.Count - 1].Length != 0) chain.Add(string.Empty);
        }

        private void RestoreScrollAnchor(string key, int offset, List<string> chain)
        {
            if (items.Count == 0)
            {
                scrollOffset = 0;
                return;
            }
            int index = IndexOfKey(key);
            bool exact = index >= 0;
            if (!exact && chain != null)
            {
                for (int i = 1; i < chain.Count && index < 0; i++) index = IndexOfKey(chain[i]);
            }
            if (index < 0) index = 0;
            scrollOffset = index * RowH + (exact ? Math.Max(0, offset) : 0);
            ClampScroll();
        }

        private void EnsureVisible(int index)
        {
            if (index < 0 || index >= items.Count || ViewportHeight <= 0) return;
            int top = index * RowH;
            int bottom = top + RowH;
            int newOffset = scrollOffset;
            if (top < scrollOffset) newOffset = top;
            else if (bottom > scrollOffset + ViewportHeight) newOffset = bottom - ViewportHeight;
            SetScroll(newOffset);
        }

        private void DisposeCovers()
        {
            for (int i = 0; i < items.Count; i++)
                if (items[i].Cover != null) { items[i].Cover.Dispose(); items[i].Cover = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                internalDragTimer.Stop();
                internalDragTimer.Dispose();
                internalDragPending = false;
                internalDragging = false;
                DisposeCovers();
                activeBrush.Dispose();
                hoverBrush.Dispose();
                cardBrush.Dispose();
                textBrush.Dispose();
                accentBrush.Dispose();
                subBrush.Dispose();
                chipBrush.Dispose();
                dropPen.Dispose();
                placeholderPen.Dispose();
            }
            base.Dispose(disposing);
        }

        // ===== 落点命中（主内容区条目拖出） =====

        /// <summary>按屏幕坐标返回命中的自定义集合键；未命中或命中「全部」返回 null。</summary>
        public string DropCollectionAtScreen(Point screen)
        {
            if (!Visible || collapsed) return null;
            Point p = PointToClient(screen);
            if (p.X < 0 || p.X > ClientSize.Width) return null;
            int idx = IndexAt(p.Y);
            if (idx < 0 || idx >= items.Count) return null;
            return items[idx].IsAll ? null : items[idx].Key;
        }

        /// <summary>设置外部拖动时的投放高亮（传 null/空清除）。</summary>
        public void SetExternalDropHighlight(string key)
        {
            int idx = -1;
            if (!string.IsNullOrEmpty(key))
            {
                for (int i = 0; i < items.Count; i++)
                    if (!items[i].IsAll && items[i].Key == key) { idx = i; break; }
            }
            if (idx != externalDragIndex) { externalDragIndex = idx; Invalidate(); }
        }

        // ===== 外部文件拖入（OLE） =====

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (IsInternalDragActive) { e.Effect = DragDropEffects.None; return; }
            UpdateExternalDropFeedback(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (IsInternalDragActive) { e.Effect = DragDropEffects.None; return; }
            UpdateExternalDropFeedback(e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            if (IsInternalDragActive) return;
            SetExternalDropHighlight(null);
            base.OnDragLeave(e);
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            if (IsInternalDragActive) { e.Effect = DragDropEffects.None; return; }
            string key = DropCollectionAtScreen(new Point(e.X, e.Y));
            SetExternalDropHighlight(null);
            if (key == null || ExternalDrop == null) return;
            e.Effect = ExternalDrop(key, e, true);
        }

        /// <summary>外部拖入反馈：仅自定义集合行接受文件拖放。</summary>
        private void UpdateExternalDropFeedback(DragEventArgs e)
        {
            string key = DropCollectionAtScreen(new Point(e.X, e.Y));
            e.Effect = key != null && ExternalDrop != null ? ExternalDrop(key, e, false) : DragDropEffects.None;
            SetExternalDropHighlight(key);
        }

        // ===== 布局 =====

        private int ListTop { get { return HeaderH; } }
        private int ListBottom { get { return ClientSize.Height - FooterH; } }
        private int ViewportHeight
        {
            get { int h = ListBottom - ListTop; return h > 0 ? h : 0; }
        }

        private Rectangle ItemRect(int index)
        {
            return new Rectangle(PadX, ListTop + index * RowH - scrollOffset, ClientSize.Width - PadX * 2, ItemH);
        }

        private int MaxScroll
        {
            get
            {
                int m = items.Count * RowH - ViewportHeight;
                return m > 0 ? m : 0;
            }
        }

        private void ClampScroll()
        {
            if (scrollOffset < 0) scrollOffset = 0;
            int m = MaxScroll;
            if (scrollOffset > m) scrollOffset = m;
        }

        private int IndexAt(int y)
        {
            if (y < ListTop || y >= ListBottom) return -1;
            int idx = (y - ListTop + scrollOffset) / RowH;
            return idx >= 0 && idx < items.Count ? idx : -1;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ClampScroll();
            SyncRowHover();
        }

        /// <summary>滚轮滚动（供主窗体滚轮路由调用）：每次滚动一行，避免集合行高 38px × 系统行数造成跳动过大。</summary>
        private int wheelRemainder;   // 不足一像素的滚轮累计量（单位：delta × 像素）

        public void ScrollByWheel(int delta)
        {
            if (collapsed || delta == 0 || MaxScroll <= 0) return;
            // 按像素换算并累计余数：精确式触控板每次 delta 小于 120，整除会得到 0 而完全滚不动
            wheelRemainder += delta * RowH;
            int pixels = wheelRemainder / 120;
            wheelRemainder -= pixels * 120;
            if (pixels != 0) SetScroll(scrollOffset - pixels);
        }

        private void SetScroll(int offset)
        {
            int m = MaxScroll;
            if (offset < 0) offset = 0;
            if (offset > m) offset = m;
            if (offset == scrollOffset) return;
            scrollOffset = offset;
            SyncRowHover();
            Invalidate();
        }

        // ===== 绘制 =====

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.SidebarSubBg);

            // 标题 + 表头下缘分隔线：表头文字与列表表头、左侧首个分类垂直居中于同一水平线
            if (!collapsed)
                Draw.DrawStringLeft(g, "集合", Theme.WindowTitleFont, textBrush,
                    new Rectangle(PadX + Dpi(4), 0, Math.Max(0, CollapseRect.Left - PadX - Dpi(10)), HeaderH));
            PaintCollapseButton(g);
            using (Pen sep = new Pen(Theme.NavDivider, 1))
                g.DrawLine(sep, 0, HeaderH - 1, ClientSize.Width, HeaderH - 1);
            // 右缘直接邻接内容区：边界线 + 内侧投影（画在条目之前，悬停/选中胶囊保持干净）
            Draw.DrawRailEdge(g, ClientRectangle, DpiHelper.ForControl(this), true);
            if (collapsed) return;

            // 集合行（裁剪到列表视口，随滚动位移）
            GraphicsState st = g.Save();
            g.SetClip(new Rectangle(0, ListTop, ClientSize.Width, ViewportHeight), CombineMode.Intersect);
            for (int i = scrollOffset / RowH; i < items.Count; i++)
            {
                Rectangle r = ItemRect(i);
                if (r.Y >= ListBottom) break;
                if (r.Bottom <= ListTop) continue;
                PaintItem(g, items[i], i, r);
            }
            PaintInternalDrop(g);
            g.Restore(st);

            // 滚动条：条目超出可视区时显示（iOS 细条）
            if (MaxScroll > 0) PaintScrollBar(g);

            // 底部「+ 新建集合」
            PaintFooter(g);
        }

        private Rectangle CollapseRect
        {
            get
            {
                int size = Dpi(26);
                int x = collapsed ? (ClientSize.Width - size) / 2 : ClientSize.Width - Dpi(34);
                return new Rectangle(x, (HeaderH - size) / 2, size, size);
            }
        }

        private void PaintCollapseButton(Graphics g)
        {
            if (hoverCollapse)
            {
                using (SolidBrush hover = new SolidBrush(pressedCollapse ? Theme.NavSegmentBg : Theme.NavHover))
                    Draw.FillRoundedRect(g, hover, CollapseRect, Dpi(Theme.RadiusControl));
            }
            Draw.DrawIcon(g, collapsed ? UiIconKind.PanelLeftOpen : UiIconKind.PanelLeftClose,
                CollapseRect, Theme.IconColor, DpiHelper.ForControl(this));
        }

        private void ToggleCollapsed()
        {
            if (IsInternalDragActive) CancelInternalDrag();
            collapsed = !collapsed;
            rowPointer = null;
            hoverIndex = -1;
            hoverFooter = false;
            arrowHoverIndex = -1;
            scrollbarHot = false;
            SetExternalDropHighlight(null);
            Invalidate();
            Action handler = CollapsedChanged;
            if (handler != null) handler();
        }

        private void PaintItem(Graphics g, Item item, int index, Rectangle r)
        {
            bool active = item.Key == activeKey || (item.IsAll && activeKey.Length == 0);
            if (active)
            {
                Draw.FillRoundedRect(g, activeBrush, r, Radius);
                Draw.DrawRailMarker(g, r, DpiHelper.ForControl(this));
            }
            else if (index == hoverIndex) Draw.FillRoundedRect(g, hoverBrush, r, Radius);
            if (index == externalDragIndex)
                Draw.DrawRoundedRect(g, dropPen, r, Radius);

            Rectangle arrow = ArrowRect(item, r);
            if (item.HasChildren)
            {
                if (index == arrowHoverIndex)
                    Draw.FillRoundedRect(g, hoverBrush, arrow, Dpi(Theme.RadiusChip));
                DrawTreeChevron(g, arrow, item.Expanded, active ? Theme.AccentText : Theme.TextSecondary);
            }

            int thumbSize = Dpi(ThumbSize);
            int coverX = arrow.Right + Dpi(2);
            Rectangle cover = new Rectangle(coverX, r.Y + (r.Height - thumbSize) / 2, thumbSize, thumbSize);
            if (item.IsAll)
            {
                PaintAllGlyph(g, cover, active);
            }
            else
            {
                using (GraphicsPath cp = Draw.RoundedPath(cover, Dpi(Theme.RadiusControl)))
                {
                    g.FillPath(cardBrush, cp);
                    GraphicsState cs = g.Save();
                    g.SetClip(cp, CombineMode.Intersect);
                    if (item.Cover != null) DrawCoverFilled(g, item.Cover, cover);
                    else PaintCoverPlaceholder(g, cover);
                    g.Restore(cs);
                }
            }

            Rectangle textRect = new Rectangle(cover.Right + CoverGap, r.Y, r.Right - cover.Right - CoverGap - Dpi(8), r.Height);
            Draw.DrawStringLeft(g, item.Name, Theme.NavigationFont,
                active ? accentBrush : textBrush, textRect);
            // 键盘焦点环：只在侧栏持有焦点时画，和「选中」区分开（与分类栏同一套画法）
            if (Focused && active)
            {
                using (Pen ring = new Pen(Theme.Accent, 1))
                    Draw.DrawRoundedRect(g, ring, r, Radius);
            }
        }

        private void PaintInternalDrop(Graphics g)
        {
            if (!internalDragging || internalDropEffect != DragDropEffects.Move || !internalDropHasTarget) return;
            int index = IndexOfKey(internalDropKind == CollectionMoveKind.ToRoot ? string.Empty : internalDropTargetKey);
            if (index < 0 || index >= items.Count) return;
            Rectangle row = ItemRect(index);
            if (internalDropKind == CollectionMoveKind.Into || internalDropKind == CollectionMoveKind.ToRoot)
            {
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(44, Theme.Accent)))
                    Draw.FillRoundedRect(g, fill, row, Radius);
                Draw.DrawRoundedRect(g, dropPen, row, Radius);
                return;
            }

            int y = internalDropKind == CollectionMoveKind.Before ? row.Top : row.Bottom - 1;
            if (internalDropKind == CollectionMoveKind.After && items[index].Expanded)
            {
                int last = LastVisibleSubtreeIndex(index);
                y = ItemRect(last).Bottom - 1;
            }
            int left = PadX + Dpi(4);
            int right = ClientSize.Width - PadX - Dpi(4);
            if (right <= left) return;
            g.DrawLine(dropPen, left, y, right, y);
            using (SolidBrush cap = new SolidBrush(Theme.Accent))
            {
                int r = Dpi(2);
                g.FillEllipse(cap, left - r, y - r, r * 2 + 1, r * 2 + 1);
                g.FillEllipse(cap, right - r, y - r, r * 2 + 1, r * 2 + 1);
            }
        }

        private int LastVisibleSubtreeIndex(int index)
        {
            int depth = items[index].Depth;
            int last = index;
            for (int i = index + 1; i < items.Count; i++)
            {
                if (items[i].Depth <= depth) break;
                last = i;
            }
            return last;
        }

        /// <summary>树形缩进：深层的后续层级不再继续右移，避免 16 层时文字完全消失。</summary>
        private int TreeIndent(Item item)
        {
            int depth = item == null ? 0 : Math.Max(0, Math.Min(4, item.Depth));
            return depth * Dpi(12);
        }

        private Rectangle ArrowRect(Item item, Rectangle row)
        {
            int size = Dpi(14);
            int x = row.X + Dpi(2) + TreeIndent(item);
            return new Rectangle(x, row.Y + (row.Height - size) / 2, size, size);
        }

        private static void DrawTreeChevron(Graphics g, Rectangle r, bool expanded, Color color)
        {
            int cx = r.X + r.Width / 2;
            int cy = r.Y + r.Height / 2;
            int s = Math.Max(3, r.Width / 4);
            using (Pen p = new Pen(color, 1.6f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                if (expanded)
                {
                    g.DrawLines(p, new Point[]
                    {
                        new Point(cx - s, cy - s / 2),
                        new Point(cx, cy + s / 2),
                        new Point(cx + s, cy - s / 2)
                    });
                }
                else
                {
                    g.DrawLines(p, new Point[]
                    {
                        new Point(cx - s / 2, cy - s),
                        new Point(cx + s / 2, cy),
                        new Point(cx - s / 2, cy + s)
                    });
                }
            }
        }

        /// <summary>「全部」图标：浅底圆角 + 2x2 网格点，选中时强调色。</summary>
        private void PaintAllGlyph(Graphics g, Rectangle r, bool active)
        {
            Draw.FillRoundedRect(g, cardBrush, r, Dpi(Theme.RadiusControl));
            SolidBrush b = active ? accentBrush : subBrush;
            int s = Dpi(6), gap = Dpi(3);
            int left = r.X + (r.Width - (s * 2 + gap)) / 2;
            int top = r.Y + (r.Height - (s * 2 + gap)) / 2;
            Draw.FillRoundedRect(g, b, new Rectangle(left, top, s, s), Dpi(2));
            Draw.FillRoundedRect(g, b, new Rectangle(left + s + gap, top, s, s), Dpi(2));
            Draw.FillRoundedRect(g, b, new Rectangle(left, top + s + gap, s, s), Dpi(2));
            Draw.FillRoundedRect(g, b, new Rectangle(left + s + gap, top + s + gap, s, s), Dpi(2));
        }

        /// <summary>等比裁剪填满缩略图（居中裁剪，类似 CSS cover）。</summary>
        private static void DrawCoverFilled(Graphics g, Bitmap bmp, Rectangle dest)
        {
            int bw = bmp.Width, bh = bmp.Height;
            if (bw <= 0 || bh <= 0) return;
            Rectangle src;
            if ((double)bw / bh > (double)dest.Width / dest.Height)
            {
                int w = (int)(bh * dest.Width / (double)dest.Height);
                src = new Rectangle((bw - w) / 2, 0, w, bh);
            }
            else
            {
                int h = (int)(bw * dest.Height / (double)dest.Width);
                src = new Rectangle(0, (bh - h) / 2, bw, h);
            }
            g.DrawImage(bmp, dest, src, GraphicsUnit.Pixel);
        }

        /// <summary>无封面占位：浅灰底 + 简约风景图形（缩略图尺寸）。</summary>
        private void PaintCoverPlaceholder(Graphics g, Rectangle r)
        {
            g.FillRectangle(chipBrush, r);
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            int sun = Dpi(4);
            g.DrawEllipse(placeholderPen, cx - Dpi(7), cy - Dpi(6), sun, sun);
            using (GraphicsPath m = new GraphicsPath())
            {
                m.AddLine(cx - Dpi(9), cy + Dpi(5), cx - Dpi(3), cy - Dpi(3));
                m.AddLine(cx - Dpi(3), cy - Dpi(3), cx + Dpi(1), cy + Dpi(1));
                m.AddLine(cx + Dpi(1), cy + Dpi(1), cx + Dpi(4), cy - Dpi(2));
                m.AddLine(cx + Dpi(4), cy - Dpi(2), cx + Dpi(9), cy + Dpi(5));
                g.DrawPath(placeholderPen, m);
            }
        }

        private void PaintScrollBar(Graphics g)
        {
            Rectangle track = ScrollTrackRect();
            int thumbH = ScrollThumbHeight();
            int travel = track.Height - thumbH;
            int y = travel > 0 ? track.Y + (int)((long)scrollOffset * travel / MaxScroll) : track.Y;
            bool thumbHot = scrollbarHot || scrollDragging;   // 指针在滚动条上或正在拖动：滑块加深
            using (SolidBrush b = new SolidBrush(thumbHot ? Theme.ScrollThumbHot : Theme.ScrollThumb))
                Draw.FillRoundedRect(g, b, new Rectangle(track.X, y, ScrollBarW, thumbH), ScrollBarW / 2);
        }

        private void PaintFooter(Graphics g)
        {
            // 底部「+ 新建集合」：平铺底栏，不做卡片
            int footY = ClientSize.Height - FooterH;
            using (Pen p = new Pen(Theme.NavDivider, 1))
                g.DrawLine(p, PadX, footY, ClientSize.Width - PadX, footY);
            Rectangle footRect = new Rectangle(PadX, footY + Dpi(4), ClientSize.Width - PadX * 2, FooterH - Dpi(8));
            if (hoverFooter)
            {
                using (SolidBrush b = new SolidBrush(pressedFooter ? Theme.NavSegmentBg : Theme.NavHover))
                    Draw.FillRoundedRect(g, b, footRect, Radius);
            }
            int iconSize = Dpi(18);
            Draw.DrawIcon(g, UiIconKind.Add,
                new Rectangle(footRect.X + Dpi(7), footRect.Y + (footRect.Height - iconSize) / 2, iconSize, iconSize),
                Theme.IconColor, DpiHelper.ForControl(this));
            Draw.DrawStringLeft(g, createSubfolder ? "新建子集合" : "新建集合", Theme.ButtonFont, textBrush,
                new Rectangle(footRect.X + Dpi(32), footRect.Y, footRect.Width - Dpi(36), footRect.Height));
        }

        // ===== 集合内部拖动 =====

        private CollectionMoveRequest BuildInternalDropRequest(Point client)
        {
            if (!internalDragging || !ClientRectangle.Contains(client)) return null;
            int index = IndexAt(client.Y);
            if (index < 0 || index >= items.Count) return null;
            Item target = items[index];
            CollectionMoveRequest request = new CollectionMoveRequest();
            request.SourceKey = internalDragSourceKey;
            if (target.IsAll)
            {
                request.Kind = CollectionMoveKind.ToRoot;
                return request;
            }
            if (string.Equals(target.Key, internalDragSourceKey, StringComparison.Ordinal)) return null;
            Rectangle row = ItemRect(index);
            int edge = Math.Max(1, row.Height / 4);
            int y = client.Y - row.Y;
            request.TargetKey = target.Key;
            request.Kind = y < edge ? CollectionMoveKind.Before
                : (y >= row.Height - edge ? CollectionMoveKind.After : CollectionMoveKind.Into);
            return request;
        }

        private void UpdateInternalDropFeedback(Point client)
        {
            CollectionMoveRequest request = BuildInternalDropRequest(client);
            DragDropEffects effect = DragDropEffects.None;
            if (request != null && MoveFeedback != null)
            {
                try { effect = MoveFeedback(request); }
                catch (Exception ex) { Paths.LogError(ex); effect = DragDropEffects.None; }
            }
            string targetKey = request == null ? string.Empty : (request.TargetKey ?? string.Empty);
            bool changed = effect != internalDropEffect
                || (request != null) != internalDropHasTarget
                || (request != null && request.Kind != internalDropKind)
                || !string.Equals(targetKey, internalDropTargetKey, StringComparison.Ordinal);
            internalDropEffect = effect;
            internalDropHasTarget = request != null;
            internalDropTargetKey = targetKey;
            if (request != null) internalDropKind = request.Kind;
            Cursor = effect == DragDropEffects.Move ? Cursors.SizeAll : Cursors.Default;
            if (changed) Invalidate();
        }

        private void BeginInternalDrag()
        {
            suppressClick = true;   // WinForms 在 MouseUp 前派发 Click/DoubleClick
            internalDragPending = false;
            internalDragging = true;
            internalDropEffect = DragDropEffects.None;
            internalDropTargetKey = string.Empty;
            internalDropHasTarget = false;
            Capture = true;
            internalDragTimer.Start();
            UpdateInternalDropFeedback(PointToClient(Cursor.Position));
            Invalidate();
        }

        private void AutoScrollInternalDrag()
        {
            if (!internalDragging) return;
            Point client = PointToClient(Cursor.Position);
            int edge = Dpi(24);
            int step = Dpi(10);
            if (client.Y < ListTop + edge) SetScroll(scrollOffset - step);
            else if (client.Y > ListBottom - edge) SetScroll(scrollOffset + step);
            UpdateInternalDropFeedback(client);
        }

        private void EndInternalDrag(bool suppressClickOnEnd)
        {
            bool active = internalDragPending || internalDragging;
            internalDragPending = false;
            internalDragging = false;
            internalDragTimer.Stop();
            internalDropEffect = DragDropEffects.None;
            internalDropTargetKey = string.Empty;
            internalDropHasTarget = false;
            if (Capture) Capture = false;
            if (active && suppressClickOnEnd) suppressClick = true;
            Cursor = Cursors.Default;
            SyncRowHover();
            Invalidate();
        }

        /// <summary>取消当前内部拖动；Esc、捕获丢失、无效松手和控件销毁共用。</summary>
        public void CancelInternalDrag()
        {
            EndInternalDrag(true);
        }

        // ===== 交互 =====

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            rowPointer = null;

            if (internalDragPending && (Control.MouseButtons & MouseButtons.Left) == MouseButtons.Left)
            {
                Size threshold = SystemInformation.DragSize;
                if (Math.Abs(e.X - internalDragStart.X) > threshold.Width
                    || Math.Abs(e.Y - internalDragStart.Y) > threshold.Height)
                    BeginInternalDrag();
            }
            if (internalDragging)
            {
                UpdateInternalDropFeedback(e.Location);
                return;
            }

            bool overCollapse = CollapseRect.Contains(e.Location);
            if (hoverCollapse != overCollapse) { hoverCollapse = overCollapse; Invalidate(); }
            if (overCollapse)
            {
                hoverIndex = -1;
                hoverFooter = false;
                if (arrowHoverIndex != -1) { arrowHoverIndex = -1; Invalidate(); }
                Cursor = Cursors.Default;
                return;
            }
            if (collapsed)
            {
                hoverIndex = -1;
                arrowHoverIndex = -1;
                Cursor = Cursors.Default;
                return;
            }

            if (scrollDragging)
            {
                Rectangle track = ScrollTrackRect();
                int thumbH = ScrollThumbHeight();
                int travel = track.Height - thumbH;
                if (travel > 0)
                {
                    int off = (int)((long)(e.Y - scrollGrabDy - track.Y) * MaxScroll / travel);
                    SetScroll(off);
                }
                Cursor = Cursors.Default;
                return;
            }
            if (MaxScroll > 0 && ScrollHitRect().Contains(e.Location))
            {
                if (!scrollbarHot) { scrollbarHot = true; Invalidate(); }
                if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
                if (arrowHoverIndex != -1) { arrowHoverIndex = -1; Invalidate(); }
                hoverFooter = false;
                Cursor = Cursors.Default;
                return;
            }
            if (scrollbarHot) { scrollbarHot = false; Invalidate(); }

            if (e.Y >= ClientSize.Height - FooterH)
            {
                if (!hoverFooter) { hoverFooter = true; Invalidate(); }
                if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
                if (arrowHoverIndex != -1) { arrowHoverIndex = -1; Invalidate(); }
                Cursor = Cursors.Default;
                return;
            }
            if (hoverFooter) { hoverFooter = false; Invalidate(); }

            rowPointer = e.Location;
            if (SyncRowHover()) Invalidate();
        }

        // 滚动后即使鼠标未移动，行和展开箭头也必须与当前点击目标一致。
        private bool SyncRowHover()
        {
            if (!rowPointer.HasValue || collapsed || scrollDragging || internalDragging) return false;
            Point p = rowPointer.Value;
            int idx = ClientRectangle.Contains(p) && !(MaxScroll > 0 && ScrollHitRect().Contains(p)) ? IndexAt(p.Y) : -1;
            int arrow = IsArrowAt(p, idx) ? idx : -1;
            Cursor = arrow >= 0 ? Cursors.Hand : Cursors.Default;
            if (idx == hoverIndex && arrow == arrowHoverIndex) return false;
            hoverIndex = idx;
            arrowHoverIndex = arrow;
            return true;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            rowPointer = null;
            bool dirty = hoverIndex != -1 || hoverFooter || hoverCollapse || scrollbarHot || arrowHoverIndex != -1;
            hoverIndex = -1;
            hoverFooter = false;
            hoverCollapse = false;
            scrollbarHot = false;
            arrowHoverIndex = -1;
            ClearPressed();
            if (dirty) Invalidate();
        }

        /// <summary>松开或离开时清掉按下态；按下期间指针移出目标时由悬停态自然不再高亮。</summary>
        private void ClearPressed()
        {
            if (!pressedFooter && !pressedCollapse) return;
            pressedFooter = false;
            pressedCollapse = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (internalDragging || scrollDragging) return;
            suppressClick = false;
            if (e.Button != MouseButtons.Left) return;
            if (CollapseRect.Contains(e.Location))
            {
                pressedCollapse = true;
                Invalidate();
                return;
            }
            if (collapsed) return;
            if (IndexAt(e.Y) >= 0) Focus();
            if (MaxScroll > 0 && ScrollHitRect().Contains(e.Location))
            {
                suppressClick = true;
                Rectangle thumb = ScrollThumbRect();
                if (thumb.Contains(e.Location))
                {
                    scrollDragging = true;
                    scrollGrabDy = e.Y - thumb.Y;
                    Capture = true;
                }
                else
                {
                    // 点击滑块外的轨道：按页滚动到点击位置
                    SetScroll((int)((long)(e.Y - ListTop) * MaxScroll / Math.Max(1, ViewportHeight - ScrollThumbHeight())));
                }
                return;
            }
            if (e.Y >= ClientSize.Height - FooterH)
            {
                pressedFooter = true;
                Invalidate();
                return;
            }
            int index = IndexAt(e.Y);
            if (index < 0 || index >= items.Count) return;
            Item item = items[index];
            if (item.IsAll || IsArrowAt(e.Location, index)) return;
            internalDragPending = true;
            internalDragging = false;
            internalDragSourceKey = item.Key;
            internalDragStart = e.Location;
            internalDropEffect = DragDropEffects.None;
            internalDropTargetKey = string.Empty;
            Capture = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { base.OnMouseUp(e); return; }
            handlingMouseUp = true;
            try
            {
                base.OnMouseUp(e);
                ClearPressed();
                if (scrollDragging)
                {
                    scrollDragging = false;
                    Capture = false;
                    Invalidate();
                }
                if (internalDragging)
                {
                    UpdateInternalDropFeedback(e.Location);
                    CollectionMoveRequest request = BuildInternalDropRequest(e.Location);
                    DragDropEffects effect = internalDropEffect;
                    EndInternalDrag(true);
                    if (request != null && effect == DragDropEffects.Move)
                    {
                        Action<CollectionMoveRequest> handler = MoveRequested;
                        if (handler != null) handler(request);
                    }
                    return;
                }
                if (internalDragPending) EndInternalDrag(false);
            }
            finally
            {
                handlingMouseUp = false;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (handlingMouseUp || Capture) return;
            ClearPressed();
            if (scrollDragging)
            {
                scrollDragging = scrollbarHot = false;
                Invalidate();
            }
            if (IsInternalDragActive) EndInternalDrag(true);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (suppressClick || internalDragging || scrollDragging) return;
            base.OnMouseClick(e);
            if (CollapseRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left) ToggleCollapsed();
                return;
            }
            if (collapsed) return;
            if (MaxScroll > 0 && ScrollHitRect().Contains(e.Location)) return;   // 滚动条区域不触发选中
            if (e.Y >= ClientSize.Height - FooterH)
            {
                if (e.Button == MouseButtons.Left)
                {
                    Action h = CreateRequested;
                    if (h != null) h();
                }
                return;
            }
            int idx = IndexAt(e.Y);
            if (idx < 0 || idx >= items.Count) return;
            Item it = items[idx];
            if (e.Button == MouseButtons.Left && IsArrowAt(e.Location, idx))
            {
                ToggleIndex(idx, true);
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                if (it.IsAll) return;
                Action<string, Point> h = ContextRequested;
                if (h != null) h(it.Key, PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            SelectIndex(idx);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (suppressClick || internalDragging || scrollDragging) return;
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (collapsed || CollapseRect.Contains(e.Location)) return;
            if (MaxScroll > 0 && ScrollHitRect().Contains(e.Location)) return;
            if (e.Y >= ClientSize.Height - FooterH) return;
            int idx = IndexAt(e.Y);
            if (idx < 0 || idx >= items.Count) return;
            if (IsArrowAt(e.Location, idx)) return;   // 箭头只负责展开/收起
            Action<string> h = ItemActivated;
            if (h != null) h(items[idx].Key);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollByWheel(e.Delta);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            arrowHoverIndex = -1;
            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right
                || key == Keys.Home || key == Keys.End || key == Keys.Enter || key == Keys.Space
                || key == Keys.Escape)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && IsInternalDragActive)
            {
                CancelInternalDrag();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (collapsed || items.Count == 0) return;
            int index = CurrentIndex();
            if (index < 0) index = 0;
            switch (e.KeyCode)
            {
                case Keys.Up:
                    SelectIndex(Math.Max(0, index - 1));
                    e.Handled = true;
                    break;
                case Keys.Down:
                    SelectIndex(Math.Min(items.Count - 1, index + 1));
                    e.Handled = true;
                    break;
                case Keys.Home:
                    SelectIndex(0);
                    e.Handled = true;
                    break;
                case Keys.End:
                    SelectIndex(items.Count - 1);
                    e.Handled = true;
                    break;
                case Keys.Right:
                    Item rightItem = items[index];
                    if (rightItem.HasChildren)
                    {
                        if (!rightItem.Expanded) ToggleIndex(index, false);
                        else if (index + 1 < items.Count
                            && string.Equals(items[index + 1].ParentKey, rightItem.Key, StringComparison.Ordinal))
                            SelectIndex(index + 1);
                    }
                    e.Handled = true;
                    break;
                case Keys.Left:
                    Item leftItem = items[index];
                    if (leftItem.HasChildren && leftItem.Expanded)
                    {
                        ToggleIndex(index, false);
                    }
                    else if (leftItem.Depth > 0)
                    {
                        int parent = IndexOfKey(leftItem.ParentKey);
                        SelectIndex(parent >= 0 ? parent : IndexOfKey(string.Empty));
                    }
                    e.Handled = true;
                    break;
                case Keys.Space:
                    ToggleIndex(index, false);
                    e.Handled = true;
                    break;
                case Keys.Enter:
                    Action<string> activate = ItemActivated;
                    if (activate != null) activate(items[index].Key);
                    e.Handled = true;
                    break;
            }
        }

        private int CurrentIndex()
        {
            int index = IndexOfKey(activeKey);
            return index >= 0 ? index : (items.Count > 0 ? 0 : -1);
        }

        private void SelectIndex(int index)
        {
            if (index < 0 || index >= items.Count) return;
            Item item = items[index];
            SetActive(item.Key);
            EnsureVisible(index);
            Action<string> handler = ItemSelected;
            if (handler != null) handler(item.Key);
        }

        private bool IsArrowAt(Point p, int index)
        {
            if (index < 0 || index >= items.Count) return false;
            Item item = items[index];
            return item.HasChildren && ArrowRect(item, ItemRect(index)).Contains(p);
        }

        private void ToggleIndex(int index, bool fromMouse)
        {
            if (index < 0 || index >= items.Count) return;
            Item item = items[index];
            if (!item.HasChildren) return;
            if (fromMouse)
            {
                int now = Environment.TickCount;
                if (index == lastArrowToggleIndex && unchecked(now - lastArrowToggleTick) < SystemInformation.DoubleClickTime)
                    return;
                lastArrowToggleTick = now;
                lastArrowToggleIndex = index;
            }
            Action<string, bool> handler = ToggleRequested;
            if (handler != null) handler(item.Key, !item.Expanded);
        }

        /// <summary>是否为空白区（非行/非底部按钮/非滚动条），供窗体拖动判定。</summary>
        public bool IsBlankArea(Point p)
        {
            if (CollapseRect.Contains(p)) return false;
            if (collapsed) return true;
            if (p.Y >= ClientSize.Height - FooterH) return false;
            if (MaxScroll > 0 && ScrollHitRect().Contains(p)) return false;
            return IndexAt(p.Y) < 0;
        }

        private Rectangle ScrollTrackRect()
        {
            return new Rectangle(ClientSize.Width - ScrollBarW - Dpi(3), ListTop, ScrollBarW, ViewportHeight);
        }

        private Rectangle ScrollHitRect()
        {
            return new Rectangle(ClientSize.Width - ScrollHitW, ListTop, ScrollHitW, ViewportHeight);
        }

        private int ScrollThumbHeight()
        {
            return Math.Max(Dpi(18), (int)((long)ViewportHeight * ViewportHeight / Math.Max(1, items.Count * RowH)));
        }

        private Rectangle ScrollThumbRect()
        {
            Rectangle track = ScrollTrackRect();
            int thumbH = ScrollThumbHeight();
            int travel = track.Height - thumbH;
            int y = travel > 0 ? track.Y + (int)((long)scrollOffset * travel / Math.Max(1, MaxScroll)) : track.Y;
            return new Rectangle(track.X, y, track.Width, thumbH);
        }
    }
}
