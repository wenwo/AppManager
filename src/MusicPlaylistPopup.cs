using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using AppManager.Controls;

namespace AppManager
{
    /// <summary>
    /// 迷你播放器的播放列表弹层：顶部选集合 + 搜索框，下面是扁平的歌曲列表（只画可见行、按像素滚动）。
    /// 取代原来「集合 → 数字区间 → 歌曲」的多级子菜单：几百上千首的大歌单下三级菜单既定位不到也看不全。
    /// 弹层只负责展示与选择，查询和播放由主窗体处理；点击的行始终报告完整歌单里的下标，筛选不会让下标错位。
    /// </summary>
    internal sealed class MusicPlaylistPopup : DpiAwareForm
    {
        // 以下尺寸均为 96 DPI 下的逻辑像素，使用处统一经 Dpi() 换算
        private const int PopupWidth = 320;
        private const int PopupHeight = 420;
        private const int Pad = 10;
        private const int HeaderH = 30;
        private const int SearchH = 34;
        private const int Gap = 8;
        private const int CountW = 96;

        private readonly RoundButton collectionButton = new RoundButton();
        private readonly Label countLabel = new Label();
        private readonly SearchField search = new SearchField();
        private readonly SongList list = new SongList();
        private readonly MusicPlaybackSession session;

        private List<KeyValuePair<string, string>> collections = new List<KeyValuePair<string, string>>();
        private bool anchored;
        private Point anchorTopRight;
        private bool menuOpen;      // 集合菜单展开期间弹层会瞬时失焦：此时不因失焦而关闭
        private bool picked;        // 集合菜单是用户选中某项后收起的（而不是被点到别处或按 Esc 收起）

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        /// <summary>用户改选集合：参数是集合键（"" 为全部音乐）。</summary>
        internal event Action<string> CollectionChosen;
        /// <summary>用户点了某首歌：参数是 <see cref="Songs"/> 中的下标。</summary>
        internal event Action<int> SongChosen;

        /// <summary>当前展示的完整歌单：主窗体按同一份列表播放，下标不会错位。</summary>
        internal List<string> Songs { get { return list.Songs; } }
        internal string CollectionKey { get; private set; }
        internal string CollectionName { get; private set; }
        /// <summary>筛选后露出的行数。</summary>
        internal int RowCount { get { return list.RowCount; } }
        /// <summary>第 row 行对应完整歌单里的下标；越界返回 -1。</summary>
        internal int SongIndexAtRow(int row) { return list.SongIndexAtRow(row); }

        internal MusicPlaylistPopup() : this(null) { }

        internal MusicPlaylistPopup(MusicPlaybackSession session)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.MenuBg;
            DoubleBuffered = true;
            ClientSize = new Size(PopupWidth, PopupHeight);

            collectionButton.DropDown = true;
            collectionButton.Text = "全部音乐";
            collectionButton.Click += delegate { ShowCollectionMenu(); };
            countLabel.AutoSize = false;
            countLabel.AutoEllipsis = true;
            countLabel.UseMnemonic = false;
            countLabel.TextAlign = ContentAlignment.MiddleRight;
            countLabel.Font = Theme.CaptionFont;
            countLabel.ForeColor = Theme.TextSecondary;
            search.Placeholder = "搜索歌曲…";
            search.TextChanged += delegate { list.SetFilter(search.Text); UpdateCount(); };
            list.Chosen += delegate(int index)
            {
                Action<int> handler = SongChosen;
                if (handler != null) handler(index);
                Close();
            };
            Controls.Add(list);
            Controls.Add(collectionButton);
            Controls.Add(countLabel);
            Controls.Add(search);
            LayoutChildren();
            this.session = session;
            if (session != null) session.TrackChanged += UpdateCurrentSong;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && session != null) session.TrackChanged -= UpdateCurrentSong;
            base.Dispose(disposing);
        }

        /// <summary>可切换的集合（键 → 显示名）；菜单据此列出并勾选当前集合。</summary>
        internal void SetCollections(List<KeyValuePair<string, string>> lists)
        {
            collections = lists ?? new List<KeyValuePair<string, string>>();
        }

        /// <summary>集合键对应的显示名；找不到时退回「全部音乐」。</summary>
        internal string NameOf(string key)
        {
            string wanted = key ?? string.Empty;
            foreach (KeyValuePair<string, string> item in collections)
                if (item.Key == wanted) return item.Value;
            return "全部音乐";
        }

        /// <summary>集合键是否还在：恢复出来的上次集合可能已经被删掉。</summary>
        internal bool HasCollection(string key)
        {
            string wanted = key ?? string.Empty;
            foreach (KeyValuePair<string, string> item in collections)
                if (item.Key == wanted) return true;
            return false;
        }

        /// <summary>弹层右上角对齐到屏幕上的锚点（迷你播放器列表按钮的右下角），并夹在屏幕工作区内。</summary>
        internal void AnchorTo(Point topRight)
        {
            anchored = true;
            anchorTopRight = topRight;
            ApplyAnchor();
        }

        /// <summary>开始后台读取：列表先显示占位，读完由 <see cref="SetSongs"/> 换入。</summary>
        internal void ShowLoading(string key, string name)
        {
            ShowStatus(key, name, "正在读取…");
        }

        /// <summary>读取失败：不能一直停在「正在读取…」，把原因显示出来。</summary>
        internal void ShowFailed(string key, string name, string message)
        {
            ShowStatus(key, name, "读取失败：" + message);
        }

        internal void SetSongs(List<string> songs)
        {
            SetSongs(songs, CurrentSongIndex(songs));
        }

        internal void SetSongs(List<string> songs, int currentIndex)
        {
            list.SetSongs(songs, currentIndex, search.Text);
            UpdateCount();
        }

        private int CurrentSongIndex(List<string> songs)
        {
            string path = session == null ? null : session.CurrentPath;
            if (songs == null || string.IsNullOrEmpty(path)) return -1;
            return songs.FindIndex(delegate(string song) { return string.Equals(song, path, StringComparison.OrdinalIgnoreCase); });
        }

        private void UpdateCurrentSong()
        {
            // 自动切歌只更新高亮，保留用户正在浏览的筛选和滚动位置。
            list.SetCurrent(CurrentSongIndex(Songs));
        }

        /// <summary>按曲名（不含扩展名）不区分大小写包含关键词筛选，返回完整歌单中的下标并保持原顺序。</summary>
        internal static List<int> FilterRows(IList<string> songs, string keyword)
        {
            List<int> rows = new List<int>();
            if (songs == null) return rows;
            string word = (keyword ?? string.Empty).Trim();
            for (int i = 0; i < songs.Count; i++)
            {
                string name = Path.GetFileNameWithoutExtension(songs[i] ?? string.Empty);
                if (word.Length == 0 || name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0) rows.Add(i);
            }
            return rows;
        }

        private void ShowStatus(string key, string name, string status)
        {
            CollectionKey = key ?? string.Empty;
            CollectionName = name ?? string.Empty;
            collectionButton.Text = CollectionName;
            list.SetStatus(status);
            UpdateCount();
        }

        private void UpdateCount()
        {
            int total = list.Songs.Count;
            int shown = list.RowCount;
            if (total == 0) countLabel.Text = string.Empty;
            else countLabel.Text = shown == total ? total + " 首" : shown + " / " + total + " 首";
        }

        private void LayoutChildren()
        {
            int pad = Dpi(Pad), gap = Dpi(Gap), headerH = Dpi(HeaderH), searchH = Dpi(SearchH);
            int inner = Math.Max(Dpi(120), ClientSize.Width - pad * 2);
            int countW = Dpi(CountW);
            collectionButton.SetBounds(pad, pad, Math.Max(Dpi(100), inner - countW - gap), headerH);
            countLabel.SetBounds(collectionButton.Right + gap, pad, countW, headerH);
            search.SetBounds(pad, collectionButton.Bottom + gap, inner, searchH);
            list.SetBounds(pad, search.Bottom + gap, inner,
                Math.Max(Dpi(120), ClientSize.Height - search.Bottom - gap - pad));
        }

        private void ApplyAnchor()
        {
            if (!anchored) return;
            Rectangle work = Screen.GetWorkingArea(anchorTopRight);
            int x = Math.Max(work.Left, Math.Min(anchorTopRight.X - Width, work.Right - Width));
            int y = Math.Max(work.Top, Math.Min(anchorTopRight.Y, work.Bottom - Height));
            Location = new Point(x, y);
        }

        protected override void OnDpiScaleChanged()
        {
            ClientSize = new Size(Dpi(PopupWidth), Dpi(PopupHeight));
            LayoutChildren();
            ApplyAnchor();
            base.OnDpiScaleChanged();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            search.FocusInput();   // 打开即可输入关键词
        }

        protected override void OnDeactivate(EventArgs e)
        {
            // 记录关闭原因：主窗体据此区分“还是同一次点击、想收起弹层”和“先点了别处再重新打开”。
            if (!menuOpen && !IsDisposed)
            {
                // 只有按着左键点到别处（例如迷你播放器的列表按钮）才算同一次点击的收起；
                // Esc、选歌等主动关闭时没有按键按下，不能留下标记，否则紧接着的点击会被吞一次。
                ClosedByDeactivate = (Control.MouseButtons & MouseButtons.Left) != 0;
                Close();
            }
            base.OnDeactivate(e);
        }

        /// <summary>弹层是否是因为失去焦点而关闭的（点迷你播放器的列表按钮就会这样）。</summary>
        internal bool ClosedByDeactivate { get; private set; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            // 回车播放筛选结果的第一首；焦点在集合按钮上时回车仍然归按钮（展开集合菜单）
            if (keyData == Keys.Enter && search.ContainsFocus) { list.ChooseFirst(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private List<MenuWindow.MenuItem> BuildCollectionMenu(int maxRows)
        {
            List<MenuWindow.MenuItem> items = new List<MenuWindow.MenuItem>();
            foreach (KeyValuePair<string, string> collection in collections)
            {
                string key = collection.Key;
                MenuWindow.MenuItem item = new MenuWindow.MenuItem();
                item.Text = collection.Value;
                item.Checked = key == CollectionKey;
                item.Action = delegate
                {
                    picked = true;
                    Action<string> handler = CollectionChosen;
                    if (handler != null) handler(key);
                };
                items.Add(item);
            }
            // 菜单超过工作区时保留首项“全部音乐”，其余按原顺序分组，复用现有级联菜单。
            int groupSize = maxRows;
            while (items.Count > maxRows)
            {
                var groups = new List<MenuWindow.MenuItem> { items[0] };
                for (int i = 1; i < items.Count; i += maxRows)
                {
                    var children = items.GetRange(i, Math.Min(maxRows, items.Count - i));
                    int first = (groups.Count - 1) * groupSize + 1;
                    int last = Math.Min(first + groupSize - 1, collections.Count - 1);
                    groups.Add(new MenuWindow.MenuItem {
                        Text = first + "–" + last + "  " + collections[first].Value,
                        Checked = children.Exists(delegate(MenuWindow.MenuItem item) { return item.Checked; }),
                        SubItems = children
                    });
                }
                items = groups;
                groupSize *= maxRows;
            }
            return items;
        }

        private void ShowCollectionMenu()
        {
            if (menuOpen || collections.Count == 0) return;
            Point anchor = collectionButton.PointToScreen(new Point(0, collectionButton.Height + Dpi(4)));
            Rectangle work = Screen.GetWorkingArea(anchor);
            int maxRows = Math.Max(2, (work.Height - Dpi(8)) / Dpi(32));
            MenuWindow menu = new MenuWindow(BuildCollectionMenu(maxRows), 200);
            menu.Location = new Point(Math.Max(work.Left, Math.Min(anchor.X, work.Right - menu.Width)),
                Math.Max(work.Top, Math.Min(anchor.Y, work.Bottom - menu.Height)));
            menuOpen = true;
            menu.FormClosed += delegate
            {
                menuOpen = false;
                if (IsDisposed) return;
                // 菜单项动作在菜单收起之后才执行：延后一拍再判断，避免把「刚选了集合」当成「被点到别处」
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || menuOpen) return;
                    if (picked) { picked = false; Activate(); return; }
                    // 光标在弹层内就继续留着：这次点击属于弹层（点列表行要照常播放），
                    // 菜单收起的瞬间前景窗口可能还没稳定，不能只凭前景判断；点在别处或切走窗口则连弹层一起收起
                    bool inside = RectangleToScreen(ClientRectangle).Contains(Cursor.Position);
                    if (!inside && GetForegroundWindow() != Handle) Close();
                });
            };
            menu.Show(this);
        }

        /// <summary>
        /// 扁平的歌曲行：只画可见行，按像素滚动；点击行时报告完整歌单里的下标。
        /// </summary>
        private sealed class SongList : ScrollListBase
        {
            private const int RowH = 32;

            private List<string> songs = new List<string>();
            private List<int> rows = new List<int>();   // 筛选后露出的行 → 完整歌单里的下标
            private int current = -1;                   // 完整歌单里正在播放的下标
            private int hover = -1;                     // rows 里的行号
            private string statusText = string.Empty;

            internal event Action<int> Chosen;

            internal List<string> Songs { get { return songs; } }
            internal int RowCount { get { return rows.Count; } }

            internal SongList()
            {
                BackColor = Theme.MenuBg;
                TabStop = false;
            }

            internal int SongIndexAtRow(int row) { return row >= 0 && row < rows.Count ? rows[row] : -1; }

            /// <summary>没有歌单可展示时的占位文案（读取中、读取失败、集合为空）。</summary>
            internal void SetStatus(string text)
            {
                songs = new List<string>();
                rows = new List<int>();
                current = -1;
                hover = -1;
                statusText = text ?? string.Empty;
                SetContentHeight(0);
                SetScroll(0);
                Invalidate();
            }

            internal void SetSongs(List<string> value, int currentIndex, string keyword)
            {
                songs = value ?? new List<string>();
                current = currentIndex;
                statusText = songs.Count == 0 ? "集合中暂无音乐" : string.Empty;
                SetFilter(keyword);
            }

            internal void SetCurrent(int index)
            {
                if (current == index) return;
                current = index;
                Invalidate();
            }

            internal void SetFilter(string keyword)
            {
                rows = FilterRows(songs, keyword);
                if (songs.Count > 0) statusText = rows.Count == 0 ? "没有匹配的歌曲" : string.Empty;
                hover = -1;
                SetContentHeight(rows.Count * Dpi(RowH));
                ScrollToCurrent();
                Invalidate();
            }

            /// <summary>正在播放的那首还在筛选结果里就滚到它，否则回到顶部。</summary>
            private void ScrollToCurrent()
            {
                int row = rows.IndexOf(current);
                if (row < 0) { SetScroll(0); return; }
                EnsureVisible(row * Dpi(RowH), (row + 1) * Dpi(RowH));
            }

            internal void ChooseFirst()
            {
                if (rows.Count > 0) Choose(0);
            }

            private void Choose(int row)
            {
                int song = SongIndexAtRow(row);
                if (song < 0) return;
                Action<int> handler = Chosen;
                if (handler != null) handler(song);
            }

            private int RowAt(Point client)
            {
                if (rows.Count == 0 || !ClientRectangle.Contains(client)) return -1;
                int row = (client.Y + ScrollOffset) / Dpi(RowH);
                return row >= 0 && row < rows.Count ? row : -1;
            }

            private void SetHover(int row)
            {
                if (row == hover) return;
                hover = row;
                Invalidate();
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                SetContentHeight(rows.Count * Dpi(RowH));
                ScrollToCurrent();
            }

            protected override void OnScrolled()
            {
                hover = IsHandleCreated ? RowAt(PointToClient(Cursor.Position)) : -1;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                using (SolidBrush back = new SolidBrush(Theme.MenuBg)) g.FillRectangle(back, ClientRectangle);
                int rowH = Dpi(RowH);
                SetContentHeight(rows.Count * rowH);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (rows.Count == 0)
                {
                    if (!string.IsNullOrEmpty(statusText))
                        using (SolidBrush text = new SolidBrush(Theme.TextSecondary))
                            Draw.DrawStringCenter(g, statusText, Theme.CaptionFont, text, ClientRectangle);
                    return;
                }
                int room = Math.Max(0, Width - (rows.Count * rowH > Height ? Dpi(10) : 0));
                GraphicsState state = g.Save();
                try
                {
                    g.TranslateTransform(0, -ScrollOffset);
                    int first = Math.Max(0, ScrollOffset / rowH);
                    int last = Math.Min(rows.Count - 1, (ScrollOffset + Height) / rowH);
                    for (int row = first; row <= last; row++)
                        PaintRow(g, row, new Rectangle(Dpi(4), row * rowH, Math.Max(0, room - Dpi(8)), rowH));
                }
                finally { g.Restore(state); }
                PaintScrollBar(g);
            }

            private void PaintRow(Graphics g, int row, Rectangle r)
            {
                int song = rows[row];
                bool playing = song == current;
                if (row == hover && !OnScrollBar)
                    using (SolidBrush fill = new SolidBrush(Theme.MenuHover))
                        Draw.FillRoundedRect(g, fill, r, Dpi(Theme.RadiusControl));
                if (playing)
                    using (SolidBrush bar = new SolidBrush(Theme.Accent))
                        g.FillRectangle(bar, r.X + Dpi(3), r.Y + Dpi(9), Dpi(3), Math.Max(1, r.Height - Dpi(18)));
                int left = r.X + Dpi(10);
                using (SolidBrush text = new SolidBrush(playing ? Theme.AccentText : Theme.TextPrimary))
                    Draw.DrawStringLeft(g, Path.GetFileNameWithoutExtension(songs[song]), Theme.MenuFont, text,
                        new Rectangle(left, r.Y, Math.Max(0, r.Right - Dpi(8) - left), r.Height));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                ScrollMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                SetHover(ScrollMouseMove(e) ? -1 : RowAt(e.Location));
                Cursor = hover >= 0 ? Cursors.Hand : Cursors.Default;
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (ScrollMouseUp(e) || e.Button != MouseButtons.Left) return;
                int row = RowAt(e.Location);
                if (row >= 0) Choose(row);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                SetHover(-1);
                base.OnMouseLeave(e);
            }
        }
    }
}
