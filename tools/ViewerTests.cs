using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AppManager.Controls;

namespace AppManager
{
    internal static class ViewerTests
    {
        private static int passed, failed;
        private static string root;
        private sealed class Value : IDisposable
        {
            public int Number;
            public bool Disposed;
            public void Dispose() { Disposed = true; }
        }
        private sealed class Owner : Control
        {
            public void Recreate() { RecreateHandle(); }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // 外部过滤器测试：本程序被复制成 lz4.exe，若被 libarchive 以「lz4 -d」启动，只留下标记文件后退出
            if (args.Length > 0 && args[0] == "-d")
            {
                File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "lz4-was-run.txt"), "ran");
                return 0;
            }
            Console.OutputEncoding = new UTF8Encoding(false);
            root = Path.Combine(Path.GetTempPath(), "AppManagerViewerTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Run("loader coalesces 100 switches, disposes stale result, keeps UI responsive", LoaderCoalescing);
                Run("loader clear/dispose prevents late callbacks and releases results", LoaderClose);
                Run("loader recovers after error and handle recreation", LoaderRecovery);
                Run("text UTF8, UTF16/32 BOM and legacy ANSI", TextEncodings);
                Run("text bounds, binary rejection, cancellation and file release", TextBounds);
                Run("bounded long-line text display latency", TextDisplay);
                Run("WIC transparency, aspect ratio, cancellation and file release", Images);
                Run("RW2 classification, WIC diagnostics, GDI+ isolation and limits", RawImages);
                Run("PDF renders both pages through Windows API and releases file", PdfPages);
                Run("PDF corrupt/missing/oversize/cancelled inputs recover", PdfFailures);
                Run("PDF repeated rendering releases GDI handles", PdfRepeated);
                Run("PDF first-page timeout cancels the load and unblocks navigation", PdfFirstPageTimeout);
                Run("PDF toolbar icons scale at 96 to 192 DPI", PdfToolbarDpi);
                Run("viewer rapid switch/close and text selection keys", ViewerLifecycle);
                Run("viewer resource context reports current item and preserves text body menu", ViewerResourceContext);
                Run("viewer right clicks at 96/144 dpi", ViewerRealMouseInput);
                Run("music players advance to the next track when a song ends", MusicAutoAdvance);
                Run("music keeps playing while its full view is hidden", MusicHiddenPlayback);
                Run("expanded and mini views share one engine without reloading", MusicSharedSession);
                Run("mini player commits a seek only when dragging ends", MiniSeekCommitsOnce);
                Run("video player previews a seek while dragging and commits it once", VideoSeekCommitsOnce);
                Run("video controls keep separate hit areas at 96 to 192 DPI", VideoLayout);
                Run("video clicks stay separate from slider and button gestures", VideoGestures);
                Run("video failure placeholder can retry in place after the file is fixed", VideoFailureRetry);
                Run("video fullscreen uses a single dark bar and returns the picture area", VideoFullscreenChrome);
                Run("video keyboard shortcuts cover volume, mute and fullscreen", VideoKeyboard);
                Run("music stops on a missing track and the hidden mini player pauses", MusicSilencedWhenUnreachable);
                Run("music mode changes during loading and failure keep the requested track", MusicModeDuringLoad);
                Run("music seek or previous after the last track resumes playback visibly", MusicSeekAfterEnd);
                Run("mode change or rename during the switch keeps the queued track playing", MusicSwitchWindow);
                Run("shuffle manual next reuses the queued track instead of reloading", MusicShuffleNext);
                Run("mini player cancels cross-button presses and stale seek gestures", MiniMusicGestures);
                Run("music popup follows the active song and keeps large collection menus reachable", MusicPopupState);
                Run("music controls keep distinct hit zones and release cover images", MusicControlLayout);
                Run("video output uses valid backends and detects a missing picture", VideoOutputCheck);
                Run("video failure placeholder does not block previous/next switching", VideoFailureSwitching);
                Run("video switches discard old errors and rapid toggles follow the engine", VideoRapidSwitching);
                Run("video keeps seek previews and resumes from the chosen position at EOF", VideoEndSeek);
                Run("music single-track shuffle replays; sequential end leaves the playing state", MusicSingleTrackModes);
                Run("music exit state saves atomically and loads back with hostile input filtered", MusicResumeStateFile);
                Run("restored music waits paused, seeks without engine and yields to new playback", MusicRestorePending);
                Run("restored music resumes from the saved position on play", MusicRestoreResumes);
                Run("switching collections in the mini player keeps the chosen playback order", MiniCollectionKeepsMode);
                Run("music queue search maps filtered rows without changing playback order", MusicQueueSearch);
                Run("music queue scrollbar drags, hides and keeps filtered row hit zones", MusicQueueScrollbar);
                Run("long music title stays inside its scrolling region", MusicTitleClipping);
                Run("music probe rejects short voice audio, accepts a normal song and surfaces corrupt files", MusicProbeContent);
                Run("music tags with download-site watermarks fall back to file name and defaults", MusicJunkTags);
                Run("markdown renders common syntax and keeps unsupported text", MarkdownRendering);
                Run("markdown preserves literal code, paths and wide tables", MarkdownLiterals);
                Run("markdown hostile nesting and unclosed markers stay bounded and cancellable", MarkdownHostile);
                Run("markdown/text view switch renders live edits", MarkdownViewSwitch);
                Run("document controls cancel drags, restore clean state and reject stale previews", DocumentInteraction);
                Run("text editor refuses lossy RichEdit conversions and preview tracks small resizes", TextEditingBoundaries);
                Run("text edits save with original encoding, BOM and newlines", TextSaving);
                Run("text save checks identity, content and cancellation before publishing", TextPublishSafety);
                Run("lossy decoding opens read-only; mixed newlines detected; failed save keeps original", TextSafety);
                Run("text save keeps hard links, resolves symlinks and recreates missing files", TextLinks);
                Run("PDF page navigation and image pan in both directions", ViewerNavigation);
                Run("resource routing preserves software scripts; credentials accept text", Routing);
                Run("archive zip names (UTF-8 flag, unflagged UTF-8, GBK), tree, sizes and path normalization", ArchiveZip);
                Run("archive ZIP mixed encryption flags and duplicate updates", ArchiveEncryption);
                Run("archive ZIP real entry limit and ZIP64 cancellation", ArchiveEntryLimit);
                Run("archive tar.gz/xz/bz2/zst/7z and raw gz through system libarchive; corrupt and truncated input", ArchiveLibArchive);
                Run("archive reading shares the file, honours cancellation and releases handles", ArchiveSharing);
                Run("archive viewer browse, natural/size sort, breadcrumbs, hint and switching", ArchiveViewer);
                Run("archive hostile input: odd names, raw GNU tar names, deep paths, no external filters, damaged tar.gz", ArchiveHostile);
                Run("archive entry-count precheck (EOCD/ZIP64/fake comment), streaming fallback and read budget", ArchiveLimits);
                Run("archive folder limit keeps only whole paths", ArchiveFolderLimit);
                Run("archive navigation cancels drag-off and lost capture", ArchiveGestures);
                Run("archive layout follows DPI changes with a bounded type cache", ArchiveLayout);
                Run("archive viewer sorts 60k rows by type/size/name without stalling the UI", ArchiveSortSpeed);
                Run("external pickers serialize on STA, deduplicate and keep UI responsive", PickerSerial);
                Run("external picker cancellation clears pending files and permits retry", PickerCancellation);
                Run("external picker queue bounds, failure and disposal", PickerBounds);
                Console.WriteLine("RESULT " + passed + " passed, " + failed + " failed");
                return failed == 0 ? 0 : 1;
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Run(string name, Action action)
        {
            Stopwatch watch = Stopwatch.StartNew();
            try { action(); passed++; Console.WriteLine("PASS " + name + " (" + watch.ElapsedMilliseconds + " ms)"); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex); }
        }
        private static void Check(bool condition, string message)
        { if (!condition) throw new Exception(message); }
        private static void Pump(Func<bool> done)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (!done())
            {
                Application.DoEvents();
                if (watch.ElapsedMilliseconds > 25000) throw new TimeoutException("UI wait");
                Thread.Sleep(2);
            }
            Application.DoEvents();
        }
        private static void Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }
        private static object Field(object value, string name)
        { return value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(value); }
        private static void Set(object value, string name, object item)
        { value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(value, item); }
        private static object Call(object value, string name, params object[] args)
        { return value.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(value, args); }

        private static void LoaderCoalescing()
        {
            using (Owner owner = new Owner())
            using (PreviewLoader<Value> loader = new PreviewLoader<Value>(owner))
            using (ManualResetEvent started = new ManualResetEvent(false))
            using (ManualResetEvent release = new ManualResetEvent(false))
            {
                int loads = 0, callbacks = 0, heartbeat = 0;
                Value stale = new Value();
                loader.Load(delegate(CancellationToken c) { Interlocked.Increment(ref loads); started.Set(); release.WaitOne(); return stale; },
                    delegate { throw new Exception("stale callback"); });
                Check(started.WaitOne(5000), "worker start");
                for (int i = 0; i < 100; i++)
                {
                    int number = i;
                    loader.Load(delegate(CancellationToken c) { Interlocked.Increment(ref loads); return new Value { Number = number }; },
                        delegate(Value v, Exception e) { Check(e == null && v.Number == 99, "latest value"); callbacks++; v.Dispose(); });
                }
                owner.BeginInvoke((Action)delegate { heartbeat++; });
                Pump(delegate { return heartbeat == 1; });
                Check(loads == 1, "work piled up while first blocked");
                release.Set();
                Pump(delegate { return callbacks == 1; });
                Check(loads == 2 && stale.Disposed, "bounded loads / release");
            }
        }

        private static void LoaderClose()
        {
            using (Owner owner = new Owner())
            using (ManualResetEvent started = new ManualResetEvent(false))
            using (ManualResetEvent release = new ManualResetEvent(false))
            {
                PreviewLoader<Value> loader = new PreviewLoader<Value>(owner);
                Value stale = new Value(); int callbacks = 0;
                loader.Load(delegate(CancellationToken c) { started.Set(); release.WaitOne(); return stale; }, delegate { callbacks++; });
                Check(started.WaitOne(5000), "worker start");
                loader.Clear(); loader.Dispose(); release.Set();
                Pump(delegate { return stale.Disposed; });
                loader.Load(delegate { throw new Exception("disposed load"); }, delegate { callbacks++; });
                Check(callbacks == 0, "closed callback");
            }
        }

        private static void LoaderRecovery()
        {
            using (Owner owner = new Owner())
            using (PreviewLoader<Value> loader = new PreviewLoader<Value>(owner))
            {
                bool error = false, success = false;
                loader.Load(delegate { throw new InvalidDataException(); }, delegate(Value v, Exception e) { error = e is InvalidDataException; });
                Pump(delegate { return error; });
                Value stale = new Value();
                loader.Load(delegate { return stale; }, delegate { throw new Exception("destroyed handle callback"); });
                Check(SpinWait.SpinUntil(delegate { return Field(loader, "ready") != null; }, 5000), "queued result");
                owner.Recreate();
                Check(stale.Disposed, "handle recreation retained stale result");
                loader.Load(delegate { return new Value(); }, delegate(Value v, Exception e) { success = e == null; v.Dispose(); });
                Pump(delegate { return success; });
            }
        }

        private static string WriteText(string name, string content, Encoding encoding)
        {
            string path = Path.Combine(root, name); File.WriteAllText(path, content, encoding); return path;
        }
        private static void TextEncodings()
        {
            string content = "中文证件\r\nabc 😀";
            foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true),
                Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) })
            {
                string path = WriteText("encoding.txt", content, encoding);
                Check(TextPreview.Read(path, CancellationToken.None).Content == content, encoding.WebName);
            }
            string ansi = Encoding.Default.GetString(Encoding.Default.GetBytes("中文ABC"));
            string legacy = WriteText("ansi.txt", ansi, Encoding.Default);
            Check(TextPreview.Read(legacy, CancellationToken.None).Content == ansi, "Windows code page");
            if (Encoding.Default.CodePage == 936)
            {
                File.WriteAllBytes(legacy, new byte[] { 0xEF, 0xA1, 0x41 });
                Check(TextPreview.Read(legacy, CancellationToken.None).Content == Encoding.Default.GetString(File.ReadAllBytes(legacy)), "BOM prefix false positive");
            }
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool SetDllDirectory(string path);

        private static string WriteSilence(string name, double seconds)
        {
            string path = Path.Combine(root, name);
            int rate = 8000, samples = (int)(rate * seconds);
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + samples * 2); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(samples * 2); w.Write(new byte[samples * 2]);
            }
            return path;
        }

        private static string WriteWav(string name, double seconds, int channels, int rate)
        {
            string path = Path.Combine(root, name);
            int samples = Math.Max(1, (int)(rate * seconds));
            int blockAlign = channels * 2;
            int dataBytes = samples * blockAlign;
            using (BinaryWriter w = new BinaryWriter(File.Create(path)))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + dataBytes); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)channels);
                w.Write(rate); w.Write(rate * blockAlign); w.Write((short)blockAlign); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(dataBytes); w.Write(new byte[dataBytes]);
            }
            return path;
        }

        private static void MusicProbeContent()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string mono = WriteWav("probe-voice.wav", 1, 1, 8000);
            string stereo = WriteWav("probe-song.wav", 40, 2, 44100);
            string fake = Path.Combine(root, "probe-fake.mp3");
            byte[] random = new byte[70000];
            new Random(17).NextBytes(random);
            File.WriteAllBytes(fake, random);
            using (MpvAudioProbeSession session = new MpvAudioProbeSession())
            {
                MusicProbeResult voice = session.Probe(mono, 5000, CancellationToken.None);
                Check(voice.Status == MusicProbeStatus.Success && voice.Info.HasAudioStream, "voice probe failed: " + voice.Info.Error);
                MusicFilterDecision rejected = MusicFileClassifier.Classify(mono, voice.Info, new string[0]);
                Check(!rejected.Accepted, "short voice audio was accepted");
                MusicProbeResult song = session.Probe(stereo, 5000, CancellationToken.None);
                Check(song.Status == MusicProbeStatus.Success && song.Info.HasAudioStream, "song probe failed: " + song.Info.Error);
                MusicFilterDecision accepted = MusicFileClassifier.Classify(stereo, song.Info, new string[0]);
                Check(accepted.Accepted, "normal stereo song was rejected: " + accepted.Reason);
                MusicProbeResult corrupt = session.Probe(fake, 5000, CancellationToken.None);
                Check(corrupt.Status == MusicProbeStatus.Failed || corrupt.Status == MusicProbeStatus.TimedOut,
                    "fake mp3 was treated as music: " + corrupt.Status);
            }
        }
        private static void MusicJunkTags()
        {
            // 酷我下载的歌曲：歌名、歌手、专辑都被写成 kuwo
            MusicTrackInfo info = MusicMetadata.Read(WriteTaggedMp3("孤独的王-海来阿木.mp3", "kuwo", " KuWo ", "kuwo", null));
            Check(info.Title == "孤独的王-海来阿木", "watermark title not replaced: " + info.Title);
            Check(info.Artist == "未知艺术家" && info.Album == "本地音乐", "watermark artist/album kept: " + info.Artist + " / " + info.Album);
            // 正常标签保持不变；只有歌手是水印时只替换歌手
            info = MusicMetadata.Read(WriteTaggedMp3("normal-tag.mp3", "真实歌名", "kugou", "真实专辑", null));
            Check(info.Title == "真实歌名" && info.Artist == "未知艺术家" && info.Album == "真实专辑",
                "partial watermark handled wrongly: " + info.Title + " / " + info.Artist + " / " + info.Album);
            // 歌名里只是包含 kuwo 字样不算水印
            info = MusicMetadata.Read(WriteTaggedMp3("contains.mp3", "kuwo remix", "歌手", "专辑", null));
            Check(info.Title == "kuwo remix", "title containing watermark word was replaced: " + info.Title);
            // 叫 Unknown 的真实歌名、专辑不算水印
            info = MusicMetadata.Read(WriteTaggedMp3("01.mp3", "Unknown", "Null", "Unknown", null));
            Check(info.Title == "Unknown" && info.Artist == "Null" && info.Album == "Unknown",
                "generic words treated as watermark: " + info.Title + " / " + info.Artist + " / " + info.Album);
            // ID3v2 是水印时不改用 30 字节、可能截断的 ID3v1 歌名，直接用文件名
            info = MusicMetadata.Read(WriteTaggedMp3("v1.mp3", "kuwo", "kuwo", "kuwo", "Truncated V1 Title Truncated V1"));
            Check(info.Title == "v1", "ID3v1 title replaced file name after watermark: " + info.Title);
            // 只有 ID3v1 且是水印，同样退回文件名
            string v1Only = WriteTaggedMp3("v1-only.mp3", null, null, null, "kuwo");
            info = MusicMetadata.Read(v1Only);
            Check(info.Title == "v1-only", "ID3v1 watermark kept: " + info.Title);
            // FLAC：水印回退、真实值保留
            info = MusicMetadata.Read(WriteTaggedFlac("flac-junk.flac", "TITLE=kuwo", "ARTIST=Kugou", "ALBUM=真实专辑"));
            Check(info.Title == "flac-junk" && info.Artist == "未知艺术家" && info.Album == "真实专辑",
                "FLAC watermark handled wrongly: " + info.Title + " / " + info.Artist + " / " + info.Album);
            // 没有标签的文件
            string bare = Path.Combine(root, "bare.mp3");
            File.WriteAllBytes(bare, new byte[200]);
            info = MusicMetadata.Read(bare);
            Check(info.Title == "bare" && info.Artist == "未知艺术家" && info.Album == "本地音乐", "untagged defaults changed");
        }

        private static string WriteTaggedFlac(string name, params string[] comments)
        {
            List<byte> block = new List<byte>();
            byte[] vendor = Encoding.UTF8.GetBytes("test");
            block.AddRange(BitConverter.GetBytes(vendor.Length));
            block.AddRange(vendor);
            block.AddRange(BitConverter.GetBytes(comments.Length));
            foreach (string comment in comments)
            {
                byte[] value = Encoding.UTF8.GetBytes(comment);
                block.AddRange(BitConverter.GetBytes(value.Length));
                block.AddRange(value);
            }
            List<byte> file = new List<byte>(Encoding.ASCII.GetBytes("fLaC"));
            int length = block.Count;
            // 最后一个元数据块，类型 4 = VORBIS_COMMENT，长度为 24 位大端
            file.AddRange(new byte[] { 0x80 | 4, (byte)(length >> 16), (byte)(length >> 8), (byte)length });
            file.AddRange(block);
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, file.ToArray());
            return path;
        }

        private static string WriteTaggedMp3(string name, string title, string artist, string album, string v1Title)
        {
            List<byte> file = new List<byte>();
            if (title != null)
            {
                // ID3v2.4：编码字节 3（UTF-8）在 2.4 中合法，帧长度用同步安全整数
                List<byte> frames = new List<byte>();
                AddId3Frame(frames, "TIT2", title);
                AddId3Frame(frames, "TPE1", artist);
                AddId3Frame(frames, "TALB", album);
                file.AddRange(Encoding.ASCII.GetBytes("ID3"));
                file.AddRange(new byte[] { 4, 0, 0 });
                file.AddRange(SyncSafeBytes(frames.Count));
                file.AddRange(frames);
            }
            file.AddRange(new byte[256]);
            if (v1Title != null)
            {
                byte[] v1 = new byte[128];
                Encoding.ASCII.GetBytes("TAG").CopyTo(v1, 0);
                byte[] v1Bytes = Encoding.ASCII.GetBytes(v1Title);
                Array.Copy(v1Bytes, 0, v1, 3, Math.Min(30, v1Bytes.Length));
                file.AddRange(v1);
            }
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, file.ToArray());
            return path;
        }

        private static void AddId3Frame(List<byte> frames, string id, string text)
        {
            byte[] value = Encoding.UTF8.GetBytes(text);
            frames.AddRange(Encoding.ASCII.GetBytes(id));
            frames.AddRange(SyncSafeBytes(value.Length + 1));
            frames.AddRange(new byte[] { 0, 0, 3 });
            frames.AddRange(value);
        }

        private static byte[] SyncSafeBytes(int size)
        {
            return new byte[] { (byte)((size >> 21) & 127), (byte)((size >> 14) & 127), (byte)((size >> 7) & 127), (byte)(size & 127) };
        }

        private static bool PumpUntil(Func<bool> done, int milliseconds)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (!done() && watch.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(15); }
            return done();
        }

        private static void MusicAutoAdvance()
        {
            // 播放器依赖运行目录里的 libmpv-2.dll；未安装时跳过（构建脚本会自动下载）。
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string first = WriteSilence("auto-first.wav", 0.4), second = WriteSilence("auto-second.wav", 0.4);
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
            using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(320, 48) })
            {
                host.Controls.Add(mini);
                host.Controls.Add(player);
                host.Show();
                player.Open(new List<string> { first, second }, 0);
                Check(PumpUntil(delegate { return string.Equals(player.CurrentPath, second, StringComparison.OrdinalIgnoreCase); }, 15000),
                    "full player did not advance after the song ended (current: " + player.CurrentPath + ")");
                string resume = WriteSilence("resume.wav", 3);
                player.Open(new List<string> { resume }, 0, 1.2, true);
                Check(PumpUntil(delegate { return EngineFlag(player, "pause") && !EngineFlag(player, "idle-active"); }, 10000),
                    "expanded player did not restore the paused state");
                Check(PumpUntil(delegate { return player.Position >= 1.0; }, 5000),
                    "expanded player restarted from zero (position: " + player.Position + ")");
                player.StopPlayback();
                mini.LoadPlaylist(new List<string> { first, second }, "回归", "regression", 0);
                Check(PumpUntil(delegate { return mini.CurrentIndex == 1; }, 15000), "mini player did not advance after the song ended");
                mini.Stop();
                host.Hide();
            }
        }

        private static void MusicHiddenPlayback()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string song = WriteSilence("hidden-session.wav", 8);
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(player);
                host.Show();
                player.Open(new List<string> { song }, 0);
                Check(PumpUntil(delegate { return player.HasPlaybackSession && player.Position >= 0.2; }, 10000),
                    "full player never started");
                object engine = EngineOf(player);
                player.Visible = false;
                double hiddenStart = player.Position;
                Check(PumpUntil(delegate { return player.Position >= hiddenStart + 0.2; }, 5000),
                    "playback stopped while the full view was hidden");
                Check(ReferenceEquals(engine, EngineOf(player)), "hidden player recreated its engine");
                double resumed = player.Position;
                player.Visible = true;
                Check(ReferenceEquals(engine, EngineOf(player)), "showing the player recreated its engine");
                Check(player.Position + 0.05 >= resumed, "showing the player reset its position");
                player.StopPlayback();
                Check(EngineOf(player) == null, "StopPlayback kept the engine");
                host.Hide();
            }
        }

        private static void MusicSharedSession()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string song = WriteSilence("shared-session.wav", 8);
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
            using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(320, 48) })
            {
                player.AttachSession(session);
                mini.AttachSession(session);
                host.Controls.Add(mini);
                host.Controls.Add(player);
                host.Show();
                player.Open(new List<string> { song }, 0);
                Check(PumpUntil(delegate { return session.HasSession && session.Position >= 0.2; }, 10000),
                    "shared session never started");
                object engine = EngineOf(player);
                Check(engine != null && ReferenceEquals(engine, EngineOf(mini)), "views did not share one engine");

                player.Visible = false;
                double hiddenStart = session.Position;
                Check(PumpUntil(delegate { return session.Position >= hiddenStart + 0.2 && mini.Position > hiddenStart; }, 5000),
                    "hidden full view stopped the shared session");
                Check(ReferenceEquals(engine, EngineOf(player)), "hiding the full view rebuilt its engine");

                double resumed = session.Position;
                player.Visible = true;
                Check(ReferenceEquals(engine, EngineOf(player)), "showing the full view rebuilt its engine");
                Check(session.Position + 0.05 >= resumed && resumed > 0.2, "showing the full view reset its position");

                mini.LoadPlaylist(new List<string> { song }, "回归", "regression", 0);
                Check(ReferenceEquals(engine, EngineOf(player)), "switching playlists rebuilt the engine");
                Check(PumpUntil(delegate { return session.Position >= 0.2; }, 10000), "shared session did not restart");
                player.StopPlayback();
                Check(!session.HasSession && EngineOf(player) == null, "StopPlayback kept the shared engine");
                host.Hide();
            }
        }

        private static void MiniSeekCommitsOnce()
        {
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(480, 120), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(320, 48) })
            {
                host.Controls.Add(mini);
                host.Show();
                Set(mini, "duration", 100.0);
                Set(mini, "seekRect", new Rectangle(0, 0, 200, 18));
                int seeks = 0;
                double last = -1;
                mini.SeekRequested += delegate(double seconds) { seeks++; last = seconds; };
                Call(mini, "UpdateSeek", 20);
                Call(mini, "UpdateSeek", 80);
                Call(mini, "UpdateSeek", 160);
                Check(seeks == 0, "dragging submitted a seek before mouse up");
                Set(mini, "seeking", true);
                Call(mini, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 160, 9, 0));
                Check(seeks == 1, "mouse up submitted " + seeks + " seeks");
                Check(last > 50 && last < 100, "mouse up submitted an unexpected position: " + last);
                host.Hide();
            }
        }

        private static void MiniMusicGestures()
        {
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(960, 48) })
            {
                mini.AttachSession(session);
                session.Restore(new List<string> { "A.wav", "B.wav" }, 0, 12, 100);
                Rectangle mute = (Rectangle)Field(mini, "muteRect"), seek = (Rectangle)Field(mini, "seekRect");
                MouseEventArgs click = new MouseEventArgs(MouseButtons.Left, 1, mute.X + 5, mute.Y + 5, 0);
                Call(mini, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                Call(mini, "OnMouseUp", click);
                Check(!session.Muted, "releasing over another button toggled mute");
                Call(mini, "OnMouseDown", click);
                Call(mini, "OnMouseUp", click);
                Check(session.Muted, "a normal click did not mute");

                MouseEventArgs drag = new MouseEventArgs(MouseButtons.Left, 1, seek.X + seek.Width / 2, seek.Y + 5, 0);
                int commits = 0;
                mini.SeekRequested += delegate { commits++; };
                Call(mini, "OnMouseDown", drag);
                Check((bool)Field(mini, "seeking"), "seek gesture did not start");
                Set(session, "index", 1);
                Set(session, "position", 0.0);
                Set(session, "duration", 60.0);
                Call(session, "RaiseTrackChanged");
                Call(mini, "OnMouseUp", drag);
                Check(commits == 0 && session.Position == 0 && !mini.Capture, "seek crossed the track change");
                Call(mini, "OnMouseDown", drag);
                mini.Capture = false;
                Check((double)Field(mini, "position") == 0, "cancelled seek left the preview visible");
                Call(mini, "OnMouseDown", drag);
                Call(mini, "OnMouseUp", drag);
                Check(commits == 1 && Math.Abs(session.Position - 30) < 1, "fresh seek did not commit once");
            }
        }

        private static void MusicPopupState()
        {
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            using (MusicPlaylistPopup popup = new MusicPlaylistPopup(session))
            {
                List<string> songs = new List<string>();
                for (int i = 0; i < 40; i++) songs.Add("Song" + i + ".wav");
                session.Restore(new List<string> { songs[0], songs[37], "Other.wav" }, 0, 0, 60);
                popup.SetSongs(songs);
                object list = Field(popup, "list");
                SearchField search = (SearchField)Field(popup, "search");
                search.Text = "Song";
                Check((int)Field(list, "current") == 0, "missing initial highlight");
                Set(session, "index", 1);
                Call(session, "RaiseTrackChanged");
                Check((int)Field(list, "current") == 37 && search.Text == "Song" && popup.RowCount == songs.Count
                    && (int)Call(list, "RowAt", new Point(10, 5)) == 0, "track change lost the filter, scroll position or mapped highlight");
                session.Stop();
                Check((int)Field(list, "current") == -1, "stop left a stale highlight");

                var entries = new List<KeyValuePair<string, string>>();
                for (int i = 0; i < 24; i++) entries.Add(new KeyValuePair<string, string>(i.ToString(), "集合 " + i));
                popup.SetCollections(entries);
                popup.ShowLoading("23", "集合 23");
                string selected = null;
                popup.CollectionChosen += delegate(string key) { selected = key; };
                var menus = (List<MenuWindow.MenuItem>)Call(popup, "BuildCollectionMenu", 22);
                Check(menus.Count <= 22 && menus[0].Text == "集合 0", "menu exceeds work area or lost first entry");
                MenuWindow.MenuItem last = menus[menus.Count - 1];
                Check(last.Checked && last.SubItems.Count <= 22, "current collection group is not visible");
                last.SubItems[last.SubItems.Count - 1].Action();
                Check(selected == "23", "last collection did not select the requested key");
                menus = (List<MenuWindow.MenuItem>)Call(popup, "BuildCollectionMenu", 24);
                Check(menus.Count == 24 && menus[23].Checked && menus[23].SubItems == null, "short menu should stay flat");
                popup.Dispose();
                Check(Field(session, "TrackChanged") == null, "closed popup kept a track subscription");
            }
            // 只有按住左键点到别处才留下“收起”标记；Esc、选歌这类主动关闭不能吞掉紧接着的点击
            using (MusicPlaylistPopup popup = new MusicPlaylistPopup())
            {
                popup.SetCollections(new List<KeyValuePair<string, string>> {
                    new KeyValuePair<string, string>("0", "集合 0") });
                popup.ShowLoading("0", "集合 0");
                Call(popup, "OnDeactivate", EventArgs.Empty);
                PropertyInfo closedByDeactivate = typeof(MusicPlaylistPopup).GetProperty("ClosedByDeactivate",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                Check(!(bool)closedByDeactivate.GetValue(popup, null),
                    "deactivate without a pressed button still marked the popup as a toggle");
            }
        }

        private static void MusicControlLayout()
        {
            MusicTrackInfo track = new MusicTrackInfo { Title = "R&B", Cover = new Bitmap(32, 32) };
            using (MusicPlayerControl player = new MusicPlayerControl())
            {
                Set(player, "track", track);
                foreach (int width in new[] { 500, 584, 620, 651, 652, 660, 700, 960 })
                {
                    player.Size = new Size(width, 472);
                    Call(player, "LayoutPlayer");
                    int right = 0;
                    foreach (string part in new[] { "songRect", "previousRect", "playRect", "nextRect", "modeRect", "muteRect", "volumeRect" })
                    {
                        Rectangle r = (Rectangle)Field(player, part);
                        Check(r.Width > 0 && r.Left >= right && r.Right <= width, part + " overlaps at " + width);
                        right = r.Right;
                    }
                }
                Call(player, "EnsureScaledCover");
                Check(Field(player, "scaledCover") != null, "missing cover fixture");
            }
            Check(track.Cover == null, "disposing the player kept the source cover");
        }

        private static void VideoSeekCommitsOnce()
        {
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(480, 120), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (VideoPlayerControl video = new VideoPlayerControl { Size = new Size(320, 48) })
            {
                host.Controls.Add(video);
                host.Show();
                Set(video, "duration", 100.0);
                Set(video, "pillRect", new Rectangle(0, 0, 300, 40));
                Set(video, "seekRect", new Rectangle(10, 20, 200, 4));
                int seeks = 0;
                double last = -1;
                Set(video, "seekSink", (Action<double>)delegate(double seconds) { seeks++; last = seconds; });

                Call(video, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 60, 21, 0));
                Check(seeks == 0, "mouse down submitted a seek immediately");
                Check((double)Field(video, "position") == 25, "mouse down did not update the preview position");
                Call(video, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 110, 21, 0));
                Check(seeks == 0, "dragging submitted a seek before mouse up");
                Check((double)Field(video, "position") == 50, "dragging did not update the preview position");
                Call(video, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 170, 21, 0));
                Check(seeks == 1, "mouse up submitted " + seeks + " seeks");
                Check(Math.Abs(last - 80) < 0.001, "mouse up submitted an unexpected position: " + last);
                Check(!(bool)Field(video, "seeking"), "mouse up left the player in the seeking state");

                Call(video, "UpdateSeekPreview", -1000);
                Check((double)Field(video, "position") == 0, "negative preview was not clamped to the start");
                Call(video, "UpdateSeekPreview", 1000);
                Check((double)Field(video, "position") == 100, "oversized preview was not clamped to the end");
                Check(seeks == 1, "preview updates submitted extra seeks");
                host.Hide();
            }
        }

        private static void VideoLayout()
        {
            using (DpiAwareForm form = new DpiAwareForm())
            using (VideoPlayerControl video = new VideoPlayerControl())
            {
                form.Controls.Add(video);
                foreach (int dpi in new[] { 96, 120, 144, 168, 192 })
                {
                    SetTestDpi(form, dpi, new Rectangle(10, 10, 960, 560));
                    Check(DpiHelper.ForControl(video) == dpi, "fixture did not apply " + dpi + " DPI");
                    foreach (int width in new[] { 320, 360, 400, 480, 584, 960 })
                    foreach (double seconds in new[] { 3599.0, 3600.0, 45270.0 })
                    {
                        Set(video, "duration", seconds);
                        video.Size = new Size(DpiHelper.Scale(width, dpi), DpiHelper.Scale(472, dpi));
                        Call(video, "LayoutChrome");
                        Rectangle pill = (Rectangle)Field(video, "pillRect");
                        int right = pill.Left;
                        foreach (string part in new[] { "prevRect", "playRect", "seekRect", "timeRect", "nextRect", "volSliderRect", "volRect" })
                        {
                            Rectangle r = (Rectangle)Field(video, part);
                            if (r.Width == 0 && width < 584 && (part == "timeRect" || part == "volSliderRect")) continue;
                            Check(r.Width > 0 && r.Left >= right && pill.Contains(r), part + " overlap at " + width + " / " + dpi);
                            right = r.Right;
                        }
                        Rectangle seek = (Rectangle)Field(video, "seekRect");
                        Check(((Rectangle)Field(video, "timeRect")).Width > 0 || ((Rectangle)Field(video, "volSliderRect")).IsEmpty,
                            "volume slider reappeared after hiding the time at " + width + " / " + dpi);
                        Check(seek.Width >= DpiHelper.Scale(width >= 584 ? 96 : 32, dpi), "short seek at " + width + " / " + dpi);
                        Check((bool)Call(video, "HitSeek", new Point(seek.Right, seek.Top)), "seek endpoint not clickable");
                    }
                    video.Width = DpiHelper.Scale(190, dpi);
                    Call(video, "LayoutChrome");
                    Check(((Rectangle)Field(video, "seekRect")).IsEmpty && ((Rectangle)Field(video, "playRect")).IsEmpty,
                        "invisible controls retained hit zones");
                }
                video.Width = DpiHelper.Scale(584, DpiHelper.ForControl(video));
                Set(video, "duration", 0.0);
                Call(video, "LayoutChrome");
                Rectangle track = (Rectangle)Field(video, "seekRect");
                Check(track.Width > 0 && !(bool)Call(video, "HitSeek", track.Location), "unknown duration accepted a seek");
            }
        }

        private static void VideoGestures()
        {
            using (VideoPlayerControl video = new VideoPlayerControl { Size = new Size(800, 480) })
            {
                Set(video, "fileLoaded", true);
                Set(video, "duration", 100.0);
                Call(video, "LayoutChrome");
                int seeks = 0, fullscreen = 0;
                Set(video, "seekSink", (Action<double>)delegate { seeks++; });
                video.FullscreenRequested += delegate { fullscreen++; };
                System.Windows.Forms.Timer click = (System.Windows.Forms.Timer)Field(video, "clickTimer");
                MouseEventArgs inside = new MouseEventArgs(MouseButtons.Left, 1, 300, 130, 0);
                foreach (string part in new[] { "seekRect", "volSliderRect", "playRect" })
                {
                    Rectangle r = (Rectangle)Field(video, part);
                    Call(video, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, r.Left + r.Width / 2, r.Top + r.Height / 2, 0));
                    Call(video, "OnMouseMove", inside);
                    // WinForms 先分发 Click，再分发 MouseUp，即使这次手势从操作条开始。
                    Call(video, "OnMouseClick", inside);
                    Call(video, "OnMouseUp", inside);
                    Check(!click.Enabled && !video.Capture, part + " release scheduled a play/pause or retained capture");
                }
                Check(seeks == 1, "drag did not commit once");
                Call(video, "OnMouseDown", inside);
                Call(video, "OnMouseClick", inside);
                Call(video, "OnMouseUp", inside);
                Check(click.Enabled, "video click did not schedule play/pause");
                Call(video, "OnMouseDown", inside);
                Call(video, "OnMouseDoubleClick", inside);
                Call(video, "OnMouseUp", inside);
                Check(!click.Enabled && fullscreen == 1, "double click also toggled playback");
                foreach (string part in new[] { "volSliderRect", "seekRect" })
                {
                    video.Width = DpiHelper.Scale(500, DpiHelper.ForControl(video));
                    Set(video, "duration", part == "volSliderRect" ? 0.0 : 3600.0);
                    Call(video, "LayoutChrome");
                    Rectangle r = (Rectangle)Field(video, part);
                    Check(r.Width > 0, "missing drag fixture: " + part);
                    MouseEventArgs middle = new MouseEventArgs(MouseButtons.Left, 1, r.Left + r.Width / 2, r.Top + r.Height / 2, 0);
                    Call(video, "OnMouseDown", middle);
                    int volume = (int)Field(video, "volume");
                    if (part == "volSliderRect") Set(video, "duration", 3600.0);
                    else video.Width = DpiHelper.Scale(180, DpiHelper.ForControl(video));
                    Call(video, "LayoutChrome");
                    Call(video, "OnMouseUp", middle);
                    Check(seeks == 1 && volume == (int)Field(video, "volume") && !video.Capture,
                        "layout change while dragging submitted a stale " + part);
                }
            }
        }

        private static void VideoFailureRetry()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string bad = Path.Combine(root, "retry-in-place.mp4");
            File.WriteAllText(bad, "not a video");
            using (Form host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (VideoPlayerControl video = new VideoPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(video);
                host.Show();
                int starts = 0;
                video.PlaybackStarting += delegate { starts++; };
                video.Open(new List<string> { bad }, 0);
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000), "bad video did not fail");
                object engine = Field(video, "mpv");
                Check(engine != null, "engine was released after a plain decode failure");
                // 重试仍失败：复用同一内核，不重建、不通知开播
                Call(video, "OnPlayCommand");
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000), "retry did not fail again");
                Check(object.ReferenceEquals(Field(video, "mpv"), engine) && starts == 0,
                    "failed retry rebuilt the engine or announced playback");
                // 同一路径换成有效文件：点播放原地恢复
                File.Copy(WriteSilence("retry-good.wav", 6), bad, true);
                Call(video, "OnPlayCommand");
                Check(PumpUntil(delegate { return (bool)Field(video, "fileLoaded") && !(bool)Field(video, "loadFailed"); }, 15000),
                    "retry did not recover after the file was replaced");
                Check((bool)Field(video, "playing") && starts == 1, "recovered video did not start exactly once");
                Check(object.ReferenceEquals(Field(video, "mpv"), engine), "recovery rebuilt the engine");
                Check(((Control)Field(video, "host")).Visible, "render host stayed hidden after recovery");
            }
        }

        private static void VideoFullscreenChrome()
        {
            using (DpiAwareForm form = new DpiAwareForm())
            using (VideoPlayerControl video = new VideoPlayerControl())
            {
                form.Controls.Add(video);
                SetTestDpi(form, 96, new Rectangle(10, 10, 1920, 1080));
                video.Size = new Size(1920, 1080);
                video.Fullscreen = true;
                Call(video, "LayoutChrome");
                Rectangle bar = (Rectangle)Field(video, "fullscreenBarRect");
                Rectangle area = (Rectangle)typeof(VideoPlayerControl)
                    .GetProperty("VideoArea", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(video, null);
                Check(area.Height == 1080 - DpiHelper.Scale(48, 96), "fullscreen picture height " + area.Height);
                Check(bar.Top == area.Bottom && bar.Height == DpiHelper.Scale(48, 96) && bar.Width == 1920,
                    "fullscreen bar is not the single bottom strip");
                Rectangle seek = (Rectangle)Field(video, "seekRect");
                Check(seek.Width > 1000, "fullscreen seek stayed narrow: " + seek.Width);
                Check(((Rectangle)Field(video, "prevRect")).IsEmpty && ((Rectangle)Field(video, "nextRect")).IsEmpty,
                    "fullscreen bar kept the old previous/next buttons");

                // 竖屏窄宽：时间列和滑块依次让位，进度条仍保留可拖动宽度
                SetTestDpi(form, 192, new Rectangle(10, 10, 1920, 1080));
                Set(video, "duration", 45270.0);
                foreach (int width in new[] { 300, 360, 384, 512 })
                {
                    video.Size = new Size(DpiHelper.Scale(width, 192), DpiHelper.Scale(640, 192));
                    Call(video, "LayoutChrome");
                    Rectangle narrow = (Rectangle)Field(video, "seekRect");
                    Check(narrow.Width >= DpiHelper.Scale(96, 192), "narrow fullscreen seek " + width + " -> " + narrow.Width);
                }

                video.Fullscreen = false;
                SetTestDpi(form, 96, new Rectangle(10, 10, 1920, 1080));
                Set(video, "duration", 0.0);
                video.Size = new Size(1920, 1080);
                Call(video, "LayoutChrome");
                area = (Rectangle)typeof(VideoPlayerControl)
                    .GetProperty("VideoArea", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(video, null);
                Check(area.Height < 1080 - DpiHelper.Scale(150, 96), "card mode did not restore its chrome");
                Check(((Rectangle)Field(video, "prevRect")).Width > 0, "card mode lost the previous button");
            }
        }

        private static void VideoKeyboard()
        {
            using (VideoPlayerControl video = new VideoPlayerControl { Size = new Size(800, 480) })
            {
                Set(video, "fileLoaded", true);
                MethodInfo key = typeof(VideoPlayerControl).GetMethod("ProcessCmdKey",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                int volume = (int)Field(video, "volume");
                Check((bool)key.Invoke(video, new object[] { new Message(), Keys.Up }) && (int)Field(video, "volume") == volume + 5,
                    "Up did not raise the volume");
                Check((bool)key.Invoke(video, new object[] { new Message(), Keys.Down }) && (int)Field(video, "volume") == volume,
                    "Down did not lower the volume");
                Check((bool)key.Invoke(video, new object[] { new Message(), Keys.M }) && (bool)Field(video, "muted"),
                    "M did not mute");
                Check((bool)key.Invoke(video, new object[] { new Message(), Keys.M }) && !(bool)Field(video, "muted"),
                    "M did not unmute");
                int fullscreen = 0;
                video.FullscreenRequested += delegate { fullscreen++; };
                Check((bool)key.Invoke(video, new object[] { new Message(), Keys.F }) && fullscreen == 1,
                    "F did not request fullscreen");
                // 长按重复只切换一次（lParam 第 30 位置位）
                Message held = new Message { LParam = (IntPtr)(1 << 30) };
                Check((bool)key.Invoke(video, new object[] { held, Keys.F }) && fullscreen == 1,
                    "held F toggled fullscreen repeatedly");
            }
        }

        // 随机播放只有一首时重播这一首；顺序播放到末尾停下且状态落到“未在播放”，不会卡在播放中。
        private static void MusicSingleTrackModes()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string song = WriteSilence("single-track.wav", 0.4);
            foreach (string mode in new[] { "Shuffle", "Sequential" })
            {
                using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
                using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
                {
                    host.Controls.Add(player);
                    host.Show();
                    int starts = 0;
                    player.PlaybackStarting += delegate { starts++; };
                    player.Session.SetMode((PlaybackMode)Enum.Parse(typeof(PlaybackMode), mode));
                    player.Open(new List<string> { song }, 0);
                    if (mode == "Shuffle")
                        Check(PumpUntil(delegate { return starts >= 2; }, 10000), "shuffle with a single track did not replay it (starts: " + starts + ")");
                    else
                    {
                        Check(PumpUntil(delegate { return starts >= 1 && !player.Session.IsPlaying; }, 10000),
                            "sequential single track stayed in the playing state after it ended");
                        Check(starts == 1, "sequential single track restarted");
                    }
                    host.Hide();
                }
            }
        }

        // 退出状态文件：往返、文件丢失、恶意内容、损坏、写入失败、超大列表截取都不能丢原记录或把非法路径交给播放内核。
        private static void MusicResumeStateFile()
        {
            string dir = Path.Combine(root, "resume-state");
            Directory.CreateDirectory(dir);
            string state = Path.Combine(dir, "music-state.xml");
            Check(MusicResumeState.Load(state) == null, "missing state file did not load as null");
            string a = WriteSilence("resume-a.wav", 1), b = WriteSilence("resume-b.wav", 1), c = WriteSilence("resume-c.wav", 1);
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.SetMode(PlaybackMode.Shuffle);
                session.SetVolume(35);
                session.SetMute(true);
                Check(session.Restore(new List<string> { a, b, c }, 1, 42.5, 180), "restore into an empty session failed");
                MusicResumeState.Capture(session, "col:音乐/收藏").Save(state);
            }
            Check(!File.Exists(state + ".tmp"), "temporary state file left behind");
            MusicResumeState loaded = MusicResumeState.Load(state);
            Check(loaded.Tracks.Count == 3 && loaded.Index == 1 && loaded.Tracks[1] == b, "track list/index lost: " + loaded.Index);
            Check(loaded.Position == 42.5 && loaded.Duration == 180, "position lost: " + loaded.Position + "/" + loaded.Duration);
            Check(loaded.Mode == PlaybackMode.Shuffle && loaded.Volume == 35 && loaded.Muted, "mode/volume/mute lost");
            Check(loaded.CollectionKey == "col:音乐/收藏", "collection key lost: " + loaded.CollectionKey);

            // 当前曲目被删：从后面第一首还在的开始、进度归零，但列表不删曲目（文件可能只是暂时不在）
            File.Delete(b);
            loaded = MusicResumeState.Load(state);
            Check(loaded.Tracks.Count == 3 && loaded.Index == 2 && loaded.Tracks[2] == c && loaded.Position == 0 && loaded.Duration == 0,
                "missing current track did not fall forward to the next one");
            // 往后全都不在（移动盘/网络盘没连上）：列表、曲目、进度原样保留，不被写短
            File.Delete(a); File.Delete(c);
            loaded = MusicResumeState.Load(state);
            Check(loaded.Tracks.Count == 3 && loaded.Index == 1 && loaded.Position == 42.5 && loaded.Duration == 180
                && loaded.Volume == 35 && loaded.Mode == PlaybackMode.Shuffle, "offline list was not kept as saved");

            // 往后找有上限：第一首还在的超出 50 首就不再找，原样保留
            string far = WriteSilence("resume-far.wav", 1);
            List<string> gap = new List<string>();
            for (int i = 0; i < 52; i++) gap.Add(Path.Combine(root, "resume-offline", "gap" + i + ".mp3"));
            gap.Add(far);
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.Restore(gap, 0, 12, 100);
                MusicResumeState.Capture(session, null).Save(state);
            }
            loaded = MusicResumeState.Load(state);
            Check(loaded.Index == 0 && loaded.Position == 12 && loaded.Tracks.Count == 53, "missing-track probe was not bounded");
            Check(loaded.CollectionKey == null, "absent collection key did not load as null");

            // 「全部音乐」的集合键是空字符串，要和「没有来源集合」区分开
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.Restore(new List<string> { far }, 0, 0, 0);
                MusicResumeState.Capture(session, "").Save(state);
            }
            Check(MusicResumeState.Load(state).CollectionKey == "", "\"all music\" collection key was lost");

            // 恶意或损坏的字段：网址、相对路径、非音频、越界数值、未知模式
            string good = WriteSilence("resume-good.wav", 1);
            string text = Path.Combine(root, "resume-note.txt");
            File.WriteAllText(text, "x");
            File.WriteAllText(state, "<music version=\"1\" mode=\"Bogus\" volume=\"999\" muted=\"yes\" index=\"3\" position=\"NaN\" duration=\"-5\">"
                + "<track path=\"http://example.invalid/a.mp3\"/><track path=\"relative.wav\"/><track path=\"" + text + "\"/>"
                + "<track path=\"" + good + "\"/><track/><track path=\"D:\\Music\\bad|name.mp3\"/>"
                + "<track path=\"" + good + ":evil.wav\"/><track path=\"" + good.Substring(0, 2) + "resume-good.wav\"/>"
                + "<track path=\"" + good.Substring(2) + "\"/><track path=\"" + @"\\.\" + good + "\"/></music>", new UTF8Encoding(false));
            loaded = MusicResumeState.Load(state);
            // 只剩原路径；备用数据流、盘符相对、根目录相对、设备路径都被拒绝
            Check(loaded.Tracks.Count == 1 && loaded.Tracks[0] == good && loaded.Index == 0,
                "hostile tracks were not filtered: " + string.Join(" | ", loaded.Tracks.ToArray()));
            Check(loaded.Mode == PlaybackMode.Sequential && loaded.Volume == 100 && !loaded.Muted
                && loaded.Position == 0 && loaded.Duration == 0, "hostile numbers were not normalized");
            File.WriteAllText(state, "<music version=\"9\"/>");
            Expect<InvalidDataException>(delegate { MusicResumeState.Load(state); });
            File.WriteAllText(state, "<music version=\"1\"><track");
            Expect<System.Xml.XmlException>(delegate { MusicResumeState.Load(state); });

            // 写入失败（目标被占成目录）：抛出、不留临时文件、原目标不动
            string blocked = Path.Combine(dir, "blocked.xml");
            Directory.CreateDirectory(blocked);
            Expect<IOException>(delegate { new MusicResumeState { Volume = 10 }.Save(blocked); });
            Check(Directory.Exists(blocked) && !File.Exists(blocked + ".tmp"), "failed save left a partial state");

            // 覆盖已有文件走原子替换
            new MusicResumeState { Volume = 77 }.Save(state);
            Check(MusicResumeState.Load(state).Volume == 77 && !File.Exists(state + ".tmp"), "existing state was not replaced");

            // 超大列表以当前曲目为中心截取；含 XML 非法字符的路径跳过且不打乱当前曲目
            List<string> many = new List<string>();
            string manyDir = Path.Combine(root, "resume-many");   // 不创建：同时验证读取不逐个检查 2 万个文件
            for (int i = 0; i < MusicResumeState.MaxTracks + 5000; i++) many.Add(Path.Combine(manyDir, "song" + i + ".mp3"));
            many[24001] = Path.Combine(manyDir, "bad" + '\uD800' + ".mp3");
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.Restore(many, 24000, 5, 60);
                MusicResumeState big = MusicResumeState.Capture(session, null);
                Check(big.Tracks.Count == MusicResumeState.MaxTracks - 1, "large list not capped: " + big.Tracks.Count);
                Check(big.Tracks[big.Index] == many[24000] && big.Position == 5, "capped list lost the current track");
                Check(!big.Tracks.Contains(many[24001]), "invalid XML path was kept");
                Stopwatch saveWatch = Stopwatch.StartNew();
                big.Save(state);
                saveWatch.Stop();
                Check(new FileInfo(state).Length < 4L * 1024 * 1024, "state file too large: " + new FileInfo(state).Length);
                Stopwatch loadWatch = Stopwatch.StartNew();
                MusicResumeState reread = MusicResumeState.Load(state);
                loadWatch.Stop();
                Console.WriteLine("  " + big.Tracks.Count + " tracks: save " + saveWatch.ElapsedMilliseconds + " ms (UI thread at exit), load "
                    + loadWatch.ElapsedMilliseconds + " ms (background), " + new FileInfo(state).Length / 1024 + " KiB");
                Check(reread.Tracks.Count == big.Tracks.Count && reread.Tracks[reread.Index] == many[24000] && reread.Position == 5,
                    "large list did not round-trip");
                Check(saveWatch.ElapsedMilliseconds < 1000, "saving the largest list is too slow for exit");

                // 刚发起加载还没跳到目标位置时，记住待跳转位置；播完或失败的曲目不记进度
                Set(session, "restorePending", false);
                Set(session, "position", 0.0);
                Set(session, "pendingSeek", 33.0);
                Check(MusicResumeState.Capture(session, null).Position == 33, "pending seek position was not kept");
                Set(session, "ended", true);
                Check(MusicResumeState.Capture(session, null).Position == 0, "ended track kept its position");
                Set(session, "ended", false);
                Set(session, "failure", "无法播放此音乐");
                Check(MusicResumeState.Capture(session, null).Position == 0, "failed track kept its position");
            }
        }

        // 恢复后的会话不创建内核：显示暂停、可拖进度；用户在此前或之后打开新列表时以新列表为准。
        private static void MusicRestorePending()
        {
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(320, 48) })
            {
                mini.AttachSession(session);
                Check(!session.Restore(new List<string>(), 0, 1, 1) && !session.HasTracks, "empty restore created a list");
                Check(session.Restore(new List<string> { @"D:\Music\a.mp3", @"D:\Music\b.mp3" }, 5, 300, 200), "restore failed");
                Check(session.IsRestorePending && session.Index == 1 && session.Engine == null, "restore loaded the engine or kept a bad index");
                Check(!session.IsPlaying && !session.HasSession && session.Position == 200 && session.Duration == 200,
                    "restored state is not paused at a clamped position: " + session.Position);
                Check(mini.CurrentIndex == 1 && mini.Position == 200, "mini player did not show the restored track");
                session.Seek(-3);
                Check(session.Position == 0, "pending seek below zero");
                session.Seek(75);
                Check(session.Position == 75 && session.Engine == null, "pending seek did not update the remembered position");
                Check(!session.Restore(new List<string> { @"D:\Music\c.mp3" }, 0, 0, 0) && session.PathCount == 2,
                    "restore replaced an existing list");
                session.Stop();
                Check(!session.IsRestorePending && !session.HasTracks, "stop kept the pending restore");
            }
        }

        private static void MusicRestoreResumes()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string first = WriteSilence("restore-first.wav", 1), song = WriteSilence("restore-song.wav", 8);
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(400, 200), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            {
                host.Show();
                session.SetMode(PlaybackMode.RepeatOne);
                session.SetVolume(0);
                session.Restore(new List<string> { first, song }, 1, 5, 8);
                Stopwatch sincePlay = Stopwatch.StartNew();
                session.TogglePause();
                Check(!session.IsRestorePending, "play did not consume the pending restore");
                // 从 0 开始播要 5 秒以上才到 5.2 秒；限时 3 秒，只有真的从断点续播才能通过
                Check(PumpUntil(delegate { return session.IsLoaded && session.IsPlaying && session.Position >= 5.2; }, 3000),
                    "restored track did not resume near the saved position within 3 s: " + session.Position);
                Check(session.Index == 1 && session.Position < 7.5 && sincePlay.ElapsedMilliseconds < 3000,
                    "resume started from the wrong place: " + session.Position + " after " + sincePlay.ElapsedMilliseconds + " ms");
                Check(session.Mode == PlaybackMode.RepeatOne && session.Volume == 0, "restored mode/volume changed on play");
                host.Hide();
            }
        }

        // 播放顺序只由播放器自己的设置决定：迷你播放器切换集合或点集合里的歌都不能改掉它。
        private static void MiniCollectionKeepsMode()
        {
            foreach (PlaybackMode mode in new[] { PlaybackMode.Sequential, PlaybackMode.RepeatAll, PlaybackMode.RepeatOne, PlaybackMode.Shuffle })
            {
                using (MusicPlaybackSession session = new MusicPlaybackSession())
                using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(320, 48) })
                {
                    Set(session, "engineUnavailable", true);   // 只验证顺序设置，不真正加载文件
                    mini.AttachSession(session);
                    session.SetMode(mode);
                    mini.LoadPlaylist(new List<string> { @"D:\Music\a.mp3", @"D:\Music\b.mp3" }, "集合一", "col:音乐/集合一", 0);
                    Check(session.Mode == mode, "first collection changed the order " + mode + " -> " + session.Mode);
                    mini.LoadPlaylist(new List<string> { @"D:\Music\c.mp3", @"D:\Music\d.mp3" }, "集合二", "col:音乐/集合二", 1);
                    Check(session.Mode == mode && session.Index == 1 && mini.CollectionKey == "col:音乐/集合二",
                        "switching collections changed the order " + mode + " -> " + session.Mode);
                }
            }
        }

        private static void MusicQueueSearch()
        {
            string[] songs =
            {
                @"D:\Music\Alpha Song.mp3",
                @"D:\Music\Beta Track.mp3",
                @"D:\Music\Gamma End.mp3",
                @"D:\Music\ALPHA Reprise.flac"
            };
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
            {
                Set(session, "paths", new List<string>(songs));
                Set(session, "index", 2);
                Set(session, "engineUnavailable", true);
                player.AttachSession(session);
                host.Controls.Add(player);
                host.Show();
                player.Visible = true;
                host.Activate();
                Application.DoEvents();

                Set(player, "queueVisible", true);
                Call(player, "LayoutPlayer");
                Call(player, "RebuildVisibleIndices", true);
                SearchField search = (SearchField)Field(player, "queueSearch");
                List<int> visible = (List<int>)Field(player, "visibleIndices");
                Check(visible.Count == 4 && visible[0] == 0 && visible[3] == 3, "unfiltered queue mapping changed");

                Set(player, "contentRect", new Rectangle(200, 100, 500, 84));
                Set(player, "queueFirst", 2);
                Set(player, "hover", 105);
                Set(player, "pressed", 105);
                search.Text = "ALPHA";
                Check(visible.Count == 2 && visible[0] == 0 && visible[1] == 3, "queue search was not case-insensitive");
                Check((int)Field(player, "queueFirst") == 0, "queue search did not reset the visible scroll offset");
                Check((int)Field(player, "hover") == -1 && (int)Field(player, "pressed") == -1,
                    "queue search kept stale hover/pressed rows");

                host.Size = new Size(500, 640);
                Application.DoEvents();
                Call(player, "LayoutPlayer");
                Check(search.Visible, "narrow filtered queue hid both search controls");
                search.Text = "";
                Check(((List<int>)Field(player, "visibleIndices")).Count == 4, "clearing queue search did not restore the list");
                Check(!search.Visible && (bool)Field(player, "showHeaderCount"), "narrow empty queue kept a hidden filter active");

                host.Size = new Size(900, 640);
                Application.DoEvents();
                Call(player, "LayoutPlayer");
                search.Text = "alpha";
                Set(player, "contentRect", new Rectangle(200, 100, 500, 420));
                Set(player, "queueFirst", 0);
                int hit = (int)Call(player, "HitTest", new Point(210, 147));
                Check(hit == 103, "filtered hit test did not return the original queue index: " + hit);
                Call(player, "OnMouseDoubleClick", new MouseEventArgs(MouseButtons.Right, 2, 210, 147, 0));
                Check(session.Index == 2, "right double-click started playback");
                Set(player, "contentRect", new Rectangle(200, 100, 500, 78));
                Check((int)Call(player, "HitTest", new Point(210, 147)) == -1, "blank queue tail hit an invisible song");
                Set(player, "contentRect", new Rectangle(200, 100, 500, 84));
                Call(player, "OnMouseDoubleClick", new MouseEventArgs(MouseButtons.Left, 2, 210, 147, 0));
                Check(session.Index == 3, "double-click played the visible row number instead of the mapped track");
                Check(search.Text == "alpha" && visible.Count == 2, "switching songs cleared the current queue filter");

                MethodInfo processKey = typeof(MusicPlayerControl).GetMethod("ProcessCmdKey", BindingFlags.NonPublic | BindingFlags.Instance);
                Func<Keys, bool> playerKey = delegate(Keys key)
                {
                    object[] args = { Message.Create(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero), key };
                    return (bool)processKey.Invoke(player, args);
                };
                search.FocusInput();
                Application.DoEvents();
                Check(search.ContainsFocus, "queue search did not take focus");
                Check(playerKey(Keys.Enter), "Enter in queue search was not handled");
                Check(session.Index == 0, "Enter did not play the first mapped queue row: " + session.Index);

                search.Text = "";
                Set(session, "index", 1);
                Check(playerKey(Keys.Enter), "empty queue search Enter was not handled");
                Check(session.Index == 1, "empty queue search Enter changed the current track");

                search.Text = "alpha";
                int volume = session.Volume, mappedIndex = session.Index;
                playerKey(Keys.Up);
                playerKey(Keys.Down);
                playerKey(Keys.Left);
                playerKey(Keys.Right);
                playerKey(Keys.Control | Keys.Left);
                playerKey(Keys.Control | Keys.Right);
                Check(session.Volume == volume && session.Index == mappedIndex,
                    "search-focused player shortcuts changed volume or track");

                bool closed = false;
                player.CloseRequested += delegate { closed = true; };
                Check(playerKey(Keys.Escape) && string.IsNullOrEmpty(search.Text), "first Escape did not clear queue search");
                Check(playerKey(Keys.Escape), "second Escape was not consumed by the search focus");
                Check(!closed && player.Visible, "Escape closed the player while search had focus");

                Set(player, "queueVisible", false);
                Set(player, "queueSearchForceVisible", false);
                Check(playerKey(Keys.Control | Keys.F), "Ctrl+F in the visible player was not handled");
                Check((bool)Field(player, "queueVisible") && search.Visible, "Ctrl+F did not reveal the current queue search");
                player.Visible = false;
                Set(player, "queueVisible", false);
                Set(player, "queueSearchForceVisible", false);
                playerKey(Keys.Control | Keys.F);
                Check(!(bool)Field(player, "queueVisible") && !(bool)Field(player, "queueSearchForceVisible"),
                    "hidden player swallowed the main window Ctrl+F");
                player.Visible = true;

                Set(player, "queueVisible", true);
                Call(player, "LayoutPlayer");
                search.Text = "beta";
                visible = (List<int>)Field(player, "visibleIndices");
                Check(visible.Count == 1 && visible[0] == 1, "beta search did not select its queue row");
                string renamed = @"D:\Music\Omega Track.mp3";
                session.RebasePath(songs[1], renamed);
                Check(((List<int>)Field(player, "visibleIndices")).Count == 0, "non-current rename left stale search matches");
                search.Text = "omega";
                visible = (List<int>)Field(player, "visibleIndices");
                Check(visible.Count == 1 && visible[0] == 1, "non-current rename did not refresh the path snapshot");
                player.RebasePath(renamed, renamed.ToUpperInvariant());
                Check(session.PathAt(1) == renamed.ToUpperInvariant(), "case-only rename was ignored");

                search.Text = "alpha";
                player.Open(new List<string>(songs), 1);
                Check(string.IsNullOrEmpty(search.Text) && ((List<int>)Field(player, "visibleIndices")).Count == 4,
                    "opening a new queue did not clear the previous filter");
                search.Text = "alpha";
                using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl())
                {
                    mini.AttachSession(session);
                    mini.LoadPlaylist(new List<string> { songs[2] }, "另一集合", "other", 0);
                    Check(search.Text == "" && visible.Count == 1 && visible[0] == 0, "switching collections kept the old queue filter");
                    search.Text = "gamma";
                    mini.LoadPlaylist(new List<string>(), "空集合", "empty", 0);
                    Check(search.Text == "" && visible.Count == 0 && !session.HasTracks, "empty collection kept the old queue filter");
                }
                host.Hide();
            }
        }

        private static void MusicQueueScrollbar()
        {
            List<string> songs = new List<string>();
            for (int i = 0; i < 120; i++) songs.Add(@"D:\Music\Song " + i.ToString("000") + ".mp3");
            using (Form host = new Form
            {
                ShowInTaskbar = false,
                Size = new Size(900, 640),
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-2000, -2000)
            })
            using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(player);
                host.Show();
                player.Visible = true;
                host.Activate();
                Application.DoEvents();

                Set(player, "paths", songs);
                Set(player, "index", 0);
                Set(player, "queueVisible", true);
                Call(player, "LayoutPlayer");
                Call(player, "RebuildVisibleIndices", true);
                Rectangle content = (Rectangle)Field(player, "contentRect");
                Rectangle track = (Rectangle)Call(player, "QueueScrollTrackRect");
                Rectangle thumb = (Rectangle)Call(player, "QueueScrollThumbRect");
                Check(!track.IsEmpty && !thumb.IsEmpty, "long queue did not expose a scrollbar");
                Check(track.Left <= thumb.Left && thumb.Right <= track.Right
                    && track.Top <= thumb.Top && thumb.Bottom <= track.Bottom,
                    "scrollbar thumb escaped its track");
                Check(thumb.Height >= 30, "scrollbar thumb became too small to drag");
                Check((int)Call(player, "HitTest", new Point(content.Right - 8, content.Y + 5)) == 10,
                    "scrollbar hit zone was treated as a song row");

                Call(player, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, track.X + 1, track.Y + 1, 0));
                Check((bool)Field(player, "queueScrollDragging"), "scrollbar drag did not start");
                Call(player, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, track.X + 1, track.Bottom - 1, 0));
                int visibleRows = Math.Max(1, content.Height / 42);
                Check((int)Field(player, "queueFirst") == Math.Max(0, songs.Count - visibleRows),
                    "scrollbar drag did not reach the final queue page");
                Call(player, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, track.X + 1, track.Bottom - 1, 0));
                Check(!(bool)Field(player, "queueScrollDragging"), "scrollbar drag stayed active after mouse up");

                Set(player, "queueFirst", 0);
                int middle = track.Y + track.Height / 2;
                Call(player, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, track.X + 1, middle, 0));
                int jumped = (int)Field(player, "queueFirst");
                Check(jumped > 0 && jumped < songs.Count - visibleRows,
                    "clicking the scrollbar track did not jump into the queue");
                Call(player, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, track.X + 1, middle, 0));

                Set(player, "queueFirst", 10);
                Set(player, "hover", 100);
                Call(player, "SetQueueFirst", 0);
                Check((int)Field(player, "hover") != 100, "wheel scrolling left a stale hovered row");

                SearchField search = (SearchField)Field(player, "queueSearch");
                search.Text = "Song 119";
                Check(((List<int>)Field(player, "visibleIndices")).Count == 1, "queue filter did not narrow the scrollbar range");
                thumb = (Rectangle)Call(player, "QueueScrollThumbRect");
                Check(thumb.IsEmpty, "filtered single-row queue still showed a scrollbar");

                search.Text = "";
                Set(player, "paths", songs.GetRange(0, 5));
                Set(player, "index", 0);
                Call(player, "RebuildVisibleIndices", true);
                thumb = (Rectangle)Call(player, "QueueScrollThumbRect");
                Check(thumb.IsEmpty, "short queue showed a scrollbar");
                host.Hide();
            }
        }

        private static void MusicTitleClipping()
        {
            using (MusicPlayerControl player = new MusicPlayerControl())
            using (Bitmap frame = new Bitmap(480, 64, PixelFormat.Format32bppArgb))
            {
                Set(player, "track", new MusicTrackInfo { Title = "Whatever Takes (Jorgen Odegard Remix)", Artist = "Artist", Album = "Album" });
                Set(player, "songRect", new Rectangle(80, 10, 120, 40));
                Set(player, "titleScroll", 12F);
                using (Graphics g = Graphics.FromImage(frame))
                {
                    g.Clear(Color.Magenta);
                    Call(player, "DrawCurrentSong", g);
                }

                Rectangle song = (Rectangle)Field(player, "songRect");
                int outside = 0, inside = 0;
                for (int y = 0; y < frame.Height; y++)
                {
                    for (int x = 0; x < frame.Width; x++)
                    {
                        Color pixel = frame.GetPixel(x, y);
                        if (pixel.R == Color.Magenta.R && pixel.G == Color.Magenta.G && pixel.B == Color.Magenta.B) continue;
                        if (song.Contains(x, y)) inside++;
                        else outside++;
                    }
                }
                Check(outside == 0, "scrolling title painted " + outside + " pixels outside its region");
                Check(inside > 0, "scrolling title did not paint inside its region");
            }
        }

        // 视频输出只用有效的 vo 列表；有视频轨却没有画面时能识别出来，纯音频文件不误报。
        private static void VideoOutputCheck()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string image = Path.Combine(root, "video-frame.png");
            using (Bitmap frame = new Bitmap(64, 48))
            {
                using (Graphics g = Graphics.FromImage(frame)) g.Clear(Color.SteelBlue);
                frame.Save(image, ImageFormat.Png);
            }
            string song = WriteSilence("video-audio-only.wav", 1);
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (VideoPlayerControl video = new VideoPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(video);
                host.Show();
                video.Open(new List<string> { image }, 0);
                FieldInfo field = typeof(VideoPlayerControl).GetField("mpv", BindingFlags.Instance | BindingFlags.NonPublic);
                object engine = field.GetValue(video);
                Check(engine != null, "video engine failed to initialize with the configured video outputs");
                Func<bool> missing = delegate { return (bool)engine.GetType().GetMethod("VideoOutputMissing").Invoke(engine, null); };
                Func<string, bool> flag = delegate(string name)
                {
                    object[] args = { name, false };
                    return (bool)engine.GetType().GetMethod("TryGetFlag").Invoke(engine, args) && (bool)args[1];
                };
                Check(PumpUntil(delegate { return flag("vo-configured"); }, 10000), "video output never came up for a still image");
                Check(!missing(), "configured video output reported as missing");
                // 模拟“有视频轨、视频输出没起来”：取消视频轨后 VO 被撤掉，track-list 里仍有视频轨。
                engine.GetType().GetMethod("SetString", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(engine, new object[] { "vid", "no" });
                Check(PumpUntil(delegate { return !flag("vo-configured"); }, 5000), "fixture: video output stayed configured");
                Check(missing(), "video track without an output was not detected");
                video.Open(new List<string> { song }, 0);
                FieldInfo loaded = typeof(VideoPlayerControl).GetField("fileLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
                Check(PumpUntil(delegate { return (bool)loaded.GetValue(video); }, 10000), "audio-only file never loaded");
                Check(!missing(), "audio-only file reported as missing video output");
                // 关闭播放器：内核转到后台销毁，旧渲染宿主等销毁完成后才在界面线程释放
                video.Visible = false;
                Check(field.GetValue(video) == null, "engine still referenced after the player closed");
                Check(PumpUntil(delegate { return MpvShutdown.Pending == 0; }, 5000), "background destroy never finished");
                Check(PumpUntil(delegate { return video.Controls.Count == 0; }, 2000), "old video host was not released after destroy");
                host.Hide();
            }
            Check(MpvShutdown.WaitAll(1000), "player disposal left an engine behind");
        }

        // 损坏文件进入占位态后，前后切换仍应加载后续视频；退出时也要释放内核。
        private static void VideoFailureSwitching()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);

            string bad = Path.Combine(root, "corrupt-video.3gp");
            File.WriteAllText(bad, "this is not a video file");
            string missing = Path.Combine(root, "missing-video.mp4");
            string good = WriteSilence("video-after-failure.wav", 8);

            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (VideoPlayerControl video = new VideoPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(video);
                host.Show();
                int starting = 0;
                video.PlaybackStarting += delegate { starting++; };
                video.Open(new List<string> { bad, missing, good }, 0);
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000),
                    "corrupt video did not enter the failure state");
                Check(starting == 0, "corrupt video announced PlaybackStarting before its decode failure");
                string failure = (string)Field(video, "failText");
                Check(failure != null && failure.StartsWith("无法播放此视频", StringComparison.Ordinal),
                    "unexpected failure text: " + failure);

                Call(video, "Next");
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000),
                    "missing video did not enter the failure state");
                Check((string)Field(video, "failText") == "文件不存在" && starting == 0,
                    "missing video showed the wrong failure or announced playback");

                Call(video, "Next");
                Call(video, "TogglePlay");   // 尚未收到 FILE_LOADED：播放命令本身不能提前暂停音乐
                Check(starting == 0, "play command announced PlaybackStarting before the file loaded");
                Check(PumpUntil(delegate { return (bool)Field(video, "fileLoaded") && !(bool)Field(video, "loadFailed"); }, 15000),
                    "next video did not load after a failure");
                Check(starting == 1, "successfully loaded video did not announce PlaybackStarting exactly once");

                Call(video, "TogglePlay");
                Check(PumpUntil(delegate { return !(bool)Field(video, "playing"); }, 5000), "loaded video did not pause");
                Check(starting == 1, "pausing a loaded video announced PlaybackStarting");
                Call(video, "TogglePlay");
                Check(starting == 2, "resuming a loaded video did not announce PlaybackStarting exactly once");

                Call(video, "Prev");
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000),
                    "previous missing video did not fail again");
                Check(starting == 2, "returning to a missing video announced PlaybackStarting");

                Call(video, "Prev");
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000),
                    "previous corrupt video did not fail again");
                Check(starting == 2, "returning to a corrupt video announced PlaybackStarting");

                Call(video, "Next");
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 15000),
                    "missing video did not fail again during forward navigation");
                Check(starting == 2, "missing video announced PlaybackStarting during forward navigation");

                Call(video, "Next");
                Check(PumpUntil(delegate { return (bool)Field(video, "fileLoaded") && !(bool)Field(video, "loadFailed"); }, 15000),
                    "next video did not recover after repeated failures");
                Check(starting == 3, "recovered video did not announce PlaybackStarting exactly once");

                FieldInfo engineField = typeof(VideoPlayerControl).GetField("mpv", BindingFlags.Instance | BindingFlags.NonPublic);
                video.Visible = false;
                Check(engineField.GetValue(video) == null, "engine still referenced after closing a failed video");
                Check(PumpUntil(delegate { return MpvShutdown.Pending == 0; }, 5000), "background destroy never finished");
                host.Hide();
            }
            Check(MpvShutdown.WaitAll(1000), "player disposal left an engine behind");
        }

        private static void VideoRapidSwitching()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string bad = Path.Combine(root, "rapid-bad.mp4"), good = WriteSilence("rapid-good.wav", 10);
            File.WriteAllText(bad, "not a video");
            using (Form host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (VideoPlayerControl video = new VideoPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(video);
                host.Show();
                int starts = 0;
                video.PlaybackStarting += delegate { starts++; };
                video.Open(new List<string> { bad, good }, 0);
                object engine = Field(video, "mpv");
                Func<string, bool> flag = delegate(string name)
                {
                    object[] args = { name, false };
                    return (bool)engine.GetType().GetMethod("TryGetFlag").Invoke(engine, args) && (bool)args[1];
                };
                // 暂停 UI 轮询，让损坏项的 START 和 END 留在队列中，再加载下一项。
                ((System.Windows.Forms.Timer)Field(video, "pollTimer")).Stop();
                Check(PumpUntil(delegate { return flag("idle-active"); }, 5000), "bad video did not finish");
                Call(video, "Next");
                Check(PumpUntil(delegate { return (bool)Field(video, "fileLoaded") || (bool)Field(video, "loadFailed"); }, 5000)
                    && (bool)Field(video, "playing") && starts == 1, "stale failure stopped current video");
                for (int i = 0; i < 3; i++)
                {
                    Call(video, "TogglePlay");
                    Check(flag("pause") && !(bool)Field(video, "playing") && starts == i + 1, "pause state lagged");
                    Call(video, "TogglePlay");
                    Check(!flag("pause") && (bool)Field(video, "playing") && starts == i + 2, "resume state lagged");
                }
                Call(video, "Prev");
                Check(PumpUntil(delegate { return (bool)Field(video, "loadFailed"); }, 5000) && starts == 4,
                    "current decode error was discarded or announced playback");
            }
        }

        private static void VideoEndSeek()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            using (Form host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (VideoPlayerControl video = new VideoPlayerControl { Dock = DockStyle.Fill })
            {
                host.Controls.Add(video);
                host.Show();
                video.Open(new List<string> { WriteSilence("video-end.wav", 8) }, 0);
                Check(PumpUntil(delegate { return (bool)Field(video, "playing"); }, 5000), "fixture did not play");
                foreach (bool drag in new[] { true, false })
                {
                    Set(video, "position", 8.0);
                    Call(video, "CommitSeek");
                    Check(PumpUntil(delegate { return (bool)Field(video, "eofReached"); }, 5000), "fixture did not reach EOF");
                    if (drag)
                    {
                        Set(video, "seeking", true);
                        Set(video, "position", 4.0);
                        Call(video, "OnPoll", null, EventArgs.Empty);
                        Check((double)Field(video, "position") == 4, "EOF replaced the seek preview");
                        Set(video, "seeking", false);
                        Call(video, "CommitSeek");
                    }
                    Call(video, "TogglePlay");
                    Check((double)Field(video, "position") == (drag ? 4 : 0), "wrong replay position after EOF");
                    Check(PumpUntil(delegate { return (bool)Field(video, "playing") && (double)Field(video, "position") > (drag ? 4 : 0); }, 2500),
                        "playback did not advance from the selected point");
                }
            }
        }

        private static bool EngineFlag(object control, string property)
        {
            object engine = EngineOf(control);
            if (engine == null) return false;
            object[] args = { property, false };
            bool ok = (bool)engine.GetType().GetMethod("TryGetFlag").Invoke(engine, args);
            return ok && (bool)args[1];
        }

        private static object EngineOf(object control)
        {
            object session = control.GetType().GetProperty("Session").GetValue(control, null);
            if (session == null) return null;
            PropertyInfo engine = session.GetType().GetProperty("Engine", BindingFlags.Instance | BindingFlags.NonPublic);
            return engine == null ? null : engine.GetValue(session, null);
        }

        private static void MusicModeDuringLoad()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string song = WriteSilence("mode-load.wav", 8), missing = Path.Combine(root, "mode-missing.wav");
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.SetVolume(0);
                session.Open(new List<string> { song, missing }, 0, 2, true);
                session.SetMode(PlaybackMode.RepeatAll);
                Check(!session.HasQueuedNext, "queued before the first START_FILE");
                Check(PumpUntil(delegate { return session.IsLoaded && session.Position >= 1.9; }, 5000)
                    && session.Index == 0 && !session.IsPlaying && session.HasQueuedNext, "loading changed the requested song or pause state");
                session.SetMode(PlaybackMode.RepeatOne);
                Check(!session.HasQueuedNext, "single-track repeat kept a queued song");
                int starts = 0;
                session.PlaybackStarting += delegate { starts++; };
                session.Open(new List<string> { song, missing }, 0, 2, false);
                session.TogglePause();
                Check(!session.IsPlaying && PumpUntil(delegate { return session.IsLoaded; }, 5000)
                    && !session.IsPlaying && starts == 0, "pause button did not pause during load");
                session.TogglePause();
                Check(session.IsPlaying && starts == 1, "resume after an early pause did not start exactly once");
                session.Open(new List<string> { song, missing }, 0);
                session.TogglePause();
                session.TogglePause();
                Check(PumpUntil(delegate { return session.IsLoaded; }, 5000) && session.IsPlaying && starts == 2,
                    "rapid pause and resume during load lost or duplicated playback start");
                session.PlayAt(1);
                Check(PumpUntil(delegate { return session.Failure != ""; }, 5000), "missing track did not fail");
                Check(!session.IsPlaying && !session.IsLoaded, "failed track still playing");
                session.SetMode(PlaybackMode.RepeatAll);
                Check(!session.HasQueuedNext, "queued a track on a stopped engine");
                session.Next();
                Check(PumpUntil(delegate { return session.IsLoaded && session.IsPlaying; }, 5000)
                    && session.Index == 0 && session.Failure == "", "next failed to recover playback");
            }
        }

        /// <summary>播完最后一首后再拖进度或按上一首：内核会真的重播，会话状态必须跟着恢复。</summary>
        private static void MusicSeekAfterEnd()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string song = WriteSilence("seek-after-end.wav", 1.2);
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.SetVolume(0);
                session.SetMute(true);
                session.Open(new List<string> { song }, 0);
                Check(PumpUntil(delegate { return session.Ended; }, 8000), "fixture: track did not end");
                Check(!session.IsPlaying && session.Position > 1.0, "fixture: ended state is wrong");
                session.Seek(0.3);
                Check(session.IsPlaying && !session.Ended, "seek after the end did not resume the session");
                Check(PumpUntil(delegate { return session.Position > 0.6; }, 3000)
                    && !session.Ended && session.Position < session.Duration - 0.3,
                    "session position stayed frozen or jumped to the end after seek");

                // 界面上的“上一首”在进度大于 4 秒时走 Seek(0)，同样必须恢复播放
                session.Stop();
                string longer = WriteSilence("seek-after-end-long.wav", 6);
                session.Open(new List<string> { longer }, 0);
                Check(PumpUntil(delegate { return session.Ended; }, 12000), "fixture: long track did not end");
                session.Previous();
                Check(session.IsPlaying && session.Index == 0, "previous after the end did not resume playback");
                Check(PumpUntil(delegate { return session.Position > 0.4; }, 3000)
                    && !session.Ended && session.Position < session.Duration - 0.3,
                    "position stayed frozen or jumped to the end after previous replayed the track");
            }
        }

        private static string EngineName(MusicPlaybackSession session)
        {
            object engine = Field(session, "engine");
            if (engine == null) return null;
            MethodInfo read = engine.GetType().GetMethod("TryGetString",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            object[] args = { "filename", null };
            bool ok = (bool)read.Invoke(engine, args);
            return ok ? (string)args[1] : null;
        }

        private static bool EngineFlag(MusicPlaybackSession session, string name)
        {
            object engine = Field(session, "engine");
            if (engine == null) return false;
            MethodInfo read = engine.GetType().GetMethod("TryGetFlag",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
            object[] args = { name, false };
            bool ok = (bool)read.Invoke(engine, args);
            return ok && (bool)args[1];
        }

        /// <summary>
        /// 切歌的瞬间（内核已切到下一首、会话还没消费事件）改播放模式或给预排曲目改名：
        /// 不能按过时的下标删掉正在播放的队列项，否则内核空闲、12 秒后才报加载超时。
        /// </summary>
        private static void MusicSwitchWindow()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string first = WriteSilence("switch-a.wav", 1.2), second = WriteSilence("switch-b.wav", 1.2);
            string third = WriteSilence("switch-c.wav", 1.2);
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.SetVolume(0);
                session.SetMute(true);
                session.Open(new List<string> { first, second, third }, 0);
                Check(PumpUntil(delegate { return session.IsLoaded && session.IsPlaying; }, 8000), "fixture: first track did not start");
                System.Windows.Forms.Timer poll = (System.Windows.Forms.Timer)Field(session, "pollTimer");
                poll.Stop();   // 冻结会话轮询：内核照常往下播，事件先堆在队列里
                Check(PumpUntil(delegate { return string.Equals(EngineName(session), Path.GetFileName(second), StringComparison.OrdinalIgnoreCase); }, 8000),
                    "fixture: engine did not advance to the queued track");
                Check(session.Index == 0 && session.HasQueuedNext, "fixture: session consumed the switch too early");

                session.SetMode(PlaybackMode.RepeatAll);
                Check(session.Index == 1, "mode change during the switch lost the new track: index=" + session.Index);
                Check(!EngineFlag(session, "idle-active"), "mode change during the switch left the engine idle");
                poll.Start();
                Check(PumpUntil(delegate { return session.Position > 0.1; }, 4000), "playback did not continue after the mode change");
                Check(PumpUntil(delegate { return session.HasQueuedNext; }, 4000), "fixture: repeat-all did not queue the third track");

                poll.Stop();
                Check(PumpUntil(delegate { return string.Equals(EngineName(session), Path.GetFileName(third), StringComparison.OrdinalIgnoreCase); }, 8000),
                    "fixture: engine did not reach the third track");
                string renamed = Path.Combine(root, "switch-c-renamed.wav");
                session.RebasePath(third, renamed);
                Check(session.Index == 2 && session.PathAt(2) == renamed, "rename during the switch lost the current index or path");
                Check(!EngineFlag(session, "idle-active"), "rename during the switch left the engine idle");
                poll.Start();
            }
        }

        /// <summary>随机播放已经预排好下一首时，手动“下一首”应直接用它，而不是丢弃预排重新随机。</summary>
        private static void MusicShuffleNext()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            List<string> songs = new List<string>();
            for (int i = 0; i < 4; i++) songs.Add(WriteSilence("shuffle-next-" + i + ".wav", 20.0));
            using (MusicPlaybackSession session = new MusicPlaybackSession())
            {
                session.SetVolume(0);
                session.SetMute(true);
                session.SetMode(PlaybackMode.Shuffle);
                // 多跑几轮：随机目标偶然等于预排项时，修复前的实现也会“碰巧”通过。
                for (int round = 0; round < 4; round++)
                {
                    session.Stop();
                    session.SetMode(PlaybackMode.Shuffle);
                    session.Open(songs, 0);
                    Check(PumpUntil(delegate { return session.IsLoaded && session.HasQueuedNext; }, 8000),
                        "fixture: shuffle did not queue the next track in round " + round);
                    int queued = (int)Field(session, "queuedIndex");
                    Check(queued > 0 && queued < songs.Count, "fixture: queued index is invalid");
                    session.Next();
                    Check(session.HasQueuedNext, "manual next dropped the queued entry in round " + round);
                    Check(PumpUntil(delegate { return session.Index == queued; }, 2000),
                        "manual next in shuffle did not play the queued track in round " + round
                        + ": expected " + queued + ", got " + session.Index);
                }
            }
        }

        private static void MusicSilencedWhenUnreachable()
        {
            string runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppManager");
            if (!File.Exists(Path.Combine(runtime, "libmpv-2.dll"))) { Console.WriteLine("  SKIP: libmpv-2.dll not installed"); return; }
            SetDllDirectory(runtime);
            string song = WriteSilence("long-song.wav", 8);
            string missing = Path.Combine(root, "deleted-song.wav");
            using (Form host = new Form { ShowInTaskbar = false, Size = new Size(900, 640), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) })
            using (MusicPlayerControl player = new MusicPlayerControl { Dock = DockStyle.Fill })
            using (MiniMusicPlayerControl mini = new MiniMusicPlayerControl { Size = new Size(320, 48) })
            {
                host.Controls.Add(mini);
                host.Controls.Add(player);
                host.Show();
                player.Open(new List<string> { song, missing }, 0);
                Check(PumpUntil(delegate { return !EngineFlag(player, "idle-active") && !EngineFlag(player, "pause"); }, 10000), "full player never started");
                player.StepFromMiniPlayer(1);   // 下一首已被删除
                Check(PumpUntil(delegate { return EngineFlag(player, "idle-active"); }, 5000), "previous song kept playing after switching to a missing file");
                player.StopPlayback();
                mini.LoadPlaylist(new List<string> { song }, "回归", "regression", 0);
                Check(PumpUntil(delegate { return !EngineFlag(mini, "pause") && !EngineFlag(mini, "idle-active"); }, 10000), "mini player never started");
                mini.Session.Pause();
                Check(PumpUntil(delegate { return EngineFlag(mini, "pause"); }, 5000), "hidden mini player kept playing");
                mini.Stop();
                host.Hide();
            }
        }

        private static void TextSafety()
        {
            // 合法 UTF-8、带 BOM 的 UTF-8、UTF-16 与合法的系统编码文本都能无损往返，可以编辑。
            foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode })
            {
                string ok = WriteText("roundtrip.txt", "中文 abc\r\n第二行", encoding);
                Check(TextPreview.Read(ok, CancellationToken.None).ReadOnlyReason == null, "lossless " + encoding.WebName + " opened read-only");
            }
            string ansi = WriteText("roundtrip-ansi.txt", Encoding.Default.GetString(Encoding.Default.GetBytes("中文ABC")), Encoding.Default);
            Check(TextPreview.Read(ansi, CancellationToken.None).ReadOnlyReason == null, "lossless code page text opened read-only");
            // 带 UTF-8 BOM 但内容含非法字节：解码会替换字符，必须只读。
            string bomBroken = Path.Combine(root, "bom-broken.txt");
            File.WriteAllBytes(bomBroken, new byte[] { 0xEF, 0xBB, 0xBF, 0x61, 0xFF, 0xFE, 0x62 });
            Check(TextPreview.Read(bomBroken, CancellationToken.None).ReadOnlyReason != null, "lossy BOM text is editable");
            // 不是 UTF-8、系统编码也无法表示的字节序列（如 GBK 下的 0x80/0xFF）：必须只读。
            string legacyBroken = Path.Combine(root, "legacy-broken.txt");
            File.WriteAllBytes(legacyBroken, new byte[] { 0x41, 0xFF, 0x80, 0x42, 0x81 });
            TextPreview broken = TextPreview.Read(legacyBroken, CancellationToken.None);
            bool exact = TextPreview.RoundTrips(File.ReadAllBytes(legacyBroken), broken.Content, broken.Encoding);
            Check(exact == (broken.ReadOnlyReason == null), "read-only flag disagrees with round trip");
            if (Encoding.Default.CodePage == 936) Check(broken.ReadOnlyReason != null, "lossy GBK text is editable");
            // 换行：混用才提示。
            Check(TextPreview.HasMixedNewlines("a\r\nb\nc") && TextPreview.HasMixedNewlines("a\rb\nc")
                && !TextPreview.HasMixedNewlines("a\r\nb\r\nc") && !TextPreview.HasMixedNewlines("a\nb\n"), "mixed newline detection");
            string mixed = WriteText("mixed.csv", "h1,h2\r\n\"x\ny\",z\r\n", new UTF8Encoding(false));
            Check(TextPreview.Read(mixed, CancellationToken.None).MixedNewlines, "mixed newline file not flagged");
            // 写入失败（只读目标）：原文件内容不变，不留临时文件或备份。
            string locked = WriteText("locked.txt", "original", new UTF8Encoding(false));
            File.SetAttributes(locked, FileAttributes.ReadOnly);
            try
            {
                Check(TextPreview.Read(locked, CancellationToken.None).ReadOnlyReason != null,
                    "read-only file opened editable");
                bool failed = false;
                try { TextPreview.Write(locked, "changed", new UTF8Encoding(false)); }
                catch (UnauthorizedAccessException) { failed = true; }
                catch (IOException) { failed = true; }
                Check(failed && File.ReadAllText(locked) == "original", "read-only target was modified");
            }
            finally { File.SetAttributes(locked, FileAttributes.Normal); }
            TextPreview.Write(locked, "saved", new UTF8Encoding(false));
            Check(File.ReadAllText(locked) == "saved", "save after unlock failed");
            Check(Directory.GetFiles(root, ".am-*").Length == 0, "temporary or backup file left behind");
        }

        private static void TextBounds()
        {
            string path = WriteText("large.txt", new string('x', TextPreview.MaxCharacters + 1), new UTF8Encoding(false));
            TextPreview preview = TextPreview.Read(path, CancellationToken.None);
            Check(preview.Truncated && preview.Content.Length == TextPreview.MaxCharacters, "truncate");
            string prefix = new string('x', TextPreview.MaxCharacters - 1);
            foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(false), Encoding.Unicode, Encoding.UTF32 })
            {
                File.WriteAllText(path, prefix + "\uD83D\uDE00z", encoding);
                preview = TextPreview.Read(path, CancellationToken.None);
                Check(preview.Truncated && preview.ReadOnlyReason != null && preview.Content == prefix, "split surrogate " + encoding.WebName);
                File.WriteAllText(path, prefix + "z", encoding);
                preview = TextPreview.Read(path, CancellationToken.None);
                Check(!preview.Truncated && preview.ReadOnlyReason == null && preview.Content == prefix + "z", "exact limit " + encoding.WebName);
            }
            File.WriteAllText(path, new string('x', TextPreview.MaxFileBytes), new UTF8Encoding(false));
            preview = TextPreview.Read(path, CancellationToken.None);
            Check(preview.Truncated && preview.Content.Length == TextPreview.MaxCharacters && preview.ReadOnlyReason != null, "large prefix editable");
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                stream.SetLength(TextPreview.MaxFileBytes + 1L);
            Expect<InvalidDataException>(delegate { TextPreview.Read(path, CancellationToken.None); });
            File.WriteAllBytes(path, new byte[] { 65, 0, 66 });
            Expect<InvalidDataException>(delegate { TextPreview.Read(path, CancellationToken.None); });
            Expect<OperationCanceledException>(delegate { TextPreview.Read(path, new CancellationToken(true)); });
            File.Delete(path);
        }

        private static string MakeImage()
        {
            string path = Path.Combine(root, "alpha.png");
            using (Bitmap image = new Bitmap(128, 64, PixelFormat.Format32bppArgb))
            {
                image.SetPixel(0, 0, Color.FromArgb(128, 200, 100, 50)); image.Save(path, ImageFormat.Png);
            }
            return path;
        }
        private static void Images()
        {
            string path = MakeImage();
            using (Bitmap image = WicImageDecoder.Load(path, 128))
                Check(image.Width == 128 && image.Height == 64 && Math.Abs(image.GetPixel(0, 0).A - 128) <= 1, "alpha / dimensions");
            using (Bitmap image = WicImageDecoder.Load(path, 32)) Check(image.Width == 32 && image.Height == 16, "downsampling");
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Expect<OperationCanceledException>(delegate { WicImageDecoder.Load(path, 128, new CancellationToken(true)); });
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            uint code, IntPtr input, uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);

        private static string MakeExifJpeg(string name, string original, string digitized = null, string dateTime = null)
        {
            string path = Path.Combine(root, name);
            using (Bitmap bitmap = new Bitmap(4, 2))
            {
                SetExifValue(bitmap, 0x9003, original);
                SetExifValue(bitmap, 0x9004, digitized);
                SetExifValue(bitmap, 0x0132, dateTime);
                bitmap.Save(path, ImageFormat.Jpeg);
            }
            return path;
        }

        private static void SetExifValue(Bitmap bitmap, int id, string value)
        {
            if (value == null) return;
            PropertyItem item = (PropertyItem)FormatterServices.GetUninitializedObject(typeof(PropertyItem));
            item.Id = id; item.Type = 2; item.Value = Encoding.ASCII.GetBytes(value + "\0");
            item.Len = item.Value.Length;
            bitmap.SetPropertyItem(item);
        }

        private static void MakeSparse(FileStream stream, long length)
        {
            uint returned;
            if (!DeviceIoControl(stream.SafeFileHandle, 0x900C4u, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            stream.SetLength(length);
        }

        private static void RawImages()
        {
            Check(MediaRules.IsImage(@"C:\a\photo.RW2") && MediaRules.IsRawImage(@"C:\a\photo.rw2")
                && MediaRules.IsImageDocument(@"C:\a\photo.rw2"), "RW2 image classification");
            Check(MediaRules.MatchCategoryExt("照片", "photo.rw2") && MediaRules.MatchCategoryExt("证件", "photo.RW2"),
                "RW2 category inheritance");
            Check(Array.IndexOf(MediaRules.ResourceCategoryExt("照片"), ".rw2") >= 0
                && Array.IndexOf(MediaRules.ImageExt, ".rw2") >= 0, "RW2 filters");
            Check(!MediaRules.IsRawImage("photo.jpg") && MediaRules.IsImage("photo.jpg"), "JPEG affected by raw rule");

            DateTime taken;
            string original = MakeExifJpeg("original.rw2", "2020:01:02 03:04:05");
            Check(MediaInfo.TryGetTakenDate(original, out taken)
                && taken == new DateTime(2020, 1, 2, 3, 4, 5)
                && taken.Kind == DateTimeKind.Unspecified, "RW2 DateTimeOriginal");
            Check(MediaInfo.ReadTakenDate(original, out taken) == TakenDateReadResult.Found, "RW2 metadata state");

            string fallback = MakeExifJpeg("fallback.rw2", "0000:00:00 00:00:00",
                "2021:05:06 07:08:09", "2022:06:07 08:09:10");
            Check(MediaInfo.TryGetTakenDate(fallback, out taken)
                && taken == new DateTime(2021, 5, 6, 7, 8, 9), "RW2 DateTimeDigitized fallback");

            string dateTimeOnly = MakeExifJpeg("datetime.rw2", "0000:00:00 00:00:00",
                "0000:00:00 00:00:00", "2022:06:07 08:09:10");
            Check(MediaInfo.TryGetTakenDate(dateTimeOnly, out taken)
                && taken == new DateTime(2022, 6, 7, 8, 9, 10), "RW2 DateTime fallback");

            string noValidDate = MakeExifJpeg("invalid.rw2", "0000:00:00 00:00:00");
            Check(!MediaInfo.TryGetTakenDate(noValidDate, out taken), "invalid RW2 EXIF accepted");
            Check(MediaInfo.ReadTakenDate(noValidDate, out taken) == TakenDateReadResult.NoDate,
                "readable RW2 without valid EXIF was classified as retry");

            MethodInfo details = typeof(PropertiesDialog).GetMethod("ReadImageInfo", BindingFlags.NonPublic | BindingFlags.Static);
            object[] args = { original, 0, 0, null, null, null };
            details.Invoke(null, args);
            Bitmap preview = args[5] as Bitmap;
            try
            {
                Check((int)args[1] == 0 && (int)args[2] == 0 && "2020-01-02 03:04:05".Equals(args[3] as string)
                    && preview == null, "RW2 dialog did not show capture time via metadata only");
            }
            finally { if (preview != null) preview.Dispose(); }
            Check(!Icons.CanUseGdiFallback(@"C:\a\photo.RW2") && Icons.CanUseGdiFallback(@"C:\a\photo.jpg"),
                "GDI+ fallback isolation");

            bool? registered = WicImageDecoder.IsRw2WicDecoderRegistered();
            Check(registered.HasValue, "RW2 WIC decoder probe failed");
            Console.WriteLine("  RW2 WIC decoder registered: " + registered.Value);
            Check(WicImageDecoder.RawDecodeFailureMessage(false).Contains("Microsoft Raw Image Extension"), "missing decoder text");
            Check(WicImageDecoder.RawDecodeFailureMessage(true).Contains("损坏"), "failed decoder text");
            Check(WicImageDecoder.RawDecodeFailureMessage(null).Contains("无法确认"), "unknown decoder text");

            string real = Environment.GetEnvironmentVariable("APPMANAGER_RW2_SAMPLE");
            if (!string.IsNullOrEmpty(real) && File.Exists(real))
            {
                bool realOk = MediaInfo.TryGetTakenDate(real, out taken);
                if (registered == true)
                    Check(realOk && taken.Kind == DateTimeKind.Unspecified, "real RW2 capture time");
                else if (registered == false)
                    Check(!realOk, "missing RW2 decoder did not fall back");
                Console.WriteLine("  real RW2 capture time: " + (realOk ? taken.ToString("yyyy-MM-dd HH:mm:ss") : "<none>"));
            }
            else Console.WriteLine("  APPMANAGER_RW2_SAMPLE not set; real RW2 check skipped");

            string empty = Path.Combine(root, "empty.rw2"); File.WriteAllBytes(empty, new byte[0]);
            try
            {
                using (Bitmap ignored = WicImageDecoder.Load(empty, 128)) { throw new Exception("empty RW2 decoded"); }
            }
            catch (InvalidDataException ex)
            {
                Check(ex.Message == WicImageDecoder.RawDecodeFailureMessage(registered), "empty RW2 message: " + ex.Message);
            }
            Check(!MediaInfo.TryGetTakenDate(empty, out taken), "empty RW2 capture time accepted");
            Check(MediaInfo.ReadTakenDate(empty, out taken) == TakenDateReadResult.Permanent,
                "broken RW2 was not classified as a permanent decode failure");
            using (Bitmap thumb = Icons.LoadCoverSource(empty, 32)) Check(thumb == null, "empty RW2 reached GDI+ fallback");

            string oversized = MakeExifJpeg("oversized.rw2", "2020:01:02 03:04:05");
            using (FileStream stream = new FileStream(oversized, FileMode.Open, FileAccess.Write, FileShare.None))
                MakeSparse(stream, 256L * 1024 * 1024 + 1);
            Check(MediaInfo.TryGetTakenDate(oversized, out taken)
                && taken == new DateTime(2020, 1, 2, 3, 4, 5), "oversized RW2 metadata rejected");
            using (Bitmap large = WicImageDecoder.Load(oversized, 128))
                Check(large.Width == 4 && large.Height == 2, "RW2 file size limit was not removed");

            string huge = Path.Combine(root, "huge.rw2");
            using (Bitmap bitmap = new Bitmap(8193, 8192, PixelFormat.Format1bppIndexed))
                bitmap.Save(huge, ImageFormat.Png);
            try
            {
                using (Bitmap ignored = WicImageDecoder.Load(huge, 128)) { throw new Exception("oversized pixel RW2 decoded"); }
            }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("64M"), "64M pixel boundary: " + ex.Message); }
        }

        private static void TextDisplay()
        {
            using (Form form = new Form())
            using (TextViewerControl viewer = new TextViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(800, 600);
                RichTextBox box = (RichTextBox)Field(viewer, "textBox");
                IntPtr handle = form.Handle; handle = viewer.Handle; handle = box.Handle;
                string path = WriteText("long-line.txt", new string('x', TextPreview.MaxCharacters + 4096), Encoding.UTF8);
                Stopwatch elapsed = Stopwatch.StartNew();
                viewer.Open(new List<string> { path }, 0);
                Pump(delegate { return !((bool)Field(viewer, "loading")); });
                Console.WriteLine("  256K single-line RichTextBox load/display: " + elapsed.ElapsedMilliseconds + " ms");
                Check(box.TextLength == TextPreview.MaxCharacters && (bool)Field(viewer, "truncated"), "display bound");
                viewer.ClosePreview();
            }
        }

        private static string MakePdf()
        {
            string path = Path.Combine(root, "two-pages.pdf");
            if (File.Exists(path)) return path;
            string red = "1 0 0 rg 0 0 200 100 re f\n", blue = "0 0 1 rg 0 0 200 100 re f\n";
            string[] objects = { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << >> /Contents 4 0 R >>",
                "<< /Length " + red.Length + " >>\nstream\n" + red + "endstream",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << >> /Contents 6 0 R >>",
                "<< /Length " + blue.Length + " >>\nstream\n" + blue + "endstream" };
            StringBuilder pdf = new StringBuilder("%PDF-1.4\n"); List<int> offsets = new List<int>();
            for (int i = 0; i < objects.Length; i++)
            { offsets.Add(pdf.Length); pdf.Append((i + 1) + " 0 obj\n" + objects[i] + "\nendobj\n"); }
            int xref = pdf.Length;
            pdf.Append("xref\n0 7\n0000000000 65535 f \n");
            foreach (int offset in offsets) pdf.Append(offset.ToString("D10") + " 00000 n \n");
            pdf.Append("trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            File.WriteAllText(path, pdf.ToString(), Encoding.ASCII); return path;
        }
        private static Bitmap Render(string path, int page)
        {
            Task<Bitmap> task = Task.Run(delegate
            {
                int count; Bitmap image = PdfPreview.Render(path, page, 2400, CancellationToken.None, out count);
                Check(count == 2, "page count"); return image;
            });
            if (!task.Wait(25000)) throw new TimeoutException("PDF worker");
            return task.GetAwaiter().GetResult();
        }
        private static void PdfPages()
        {
            string path = MakePdf();
            using (Bitmap first = Render(path, 0))
            {
                Color pixel = first.GetPixel(first.Width / 2, first.Height / 2);
                Console.WriteLine("  PDF first page: " + first.Width + "x" + first.Height + ", center=" + pixel);
                Check(Math.Abs(first.Width / (double)first.Height - 2) < 0.02 && first.Width <= 2400 && pixel.R > 240 && pixel.B < 20, "red page");
            }
            using (Bitmap second = Render(path, 1))
            {
                Color pixel = second.GetPixel(second.Width / 2, second.Height / 2);
                Check(pixel.B > 240 && pixel.R < 20, "blue page");
            }
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        private static void PdfFailures()
        {
            string corrupt = WriteText("corrupt.pdf", "broken", Encoding.ASCII);
            foreach (string path in new string[] { corrupt, Path.Combine(root, "missing.pdf") })
            {
                bool rejected = false;
                try { using (Bitmap image = Render(path, 0)) { } }
                catch (Exception) { rejected = true; }
                Check(rejected, "invalid PDF accepted");
            }
            using (FileStream stream = File.Create(corrupt)) stream.SetLength(128L * 1024 * 1024 + 1);
            int count;
            Expect<InvalidDataException>(delegate { PdfPreview.Render(corrupt, 0, 2400, CancellationToken.None, out count); });
            Expect<OperationCanceledException>(delegate { PdfPreview.Render(MakePdf(), 0, 2400, new CancellationToken(true), out count); });
            using (Bitmap image = Render(MakePdf(), 0)) { }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flags);
        private static void PdfRepeated()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long memoryBefore = Process.GetCurrentProcess().PrivateMemorySize64;
            int before = GetGuiResources(Process.GetCurrentProcess().Handle, 0);
            for (int i = 0; i < 30; i++) using (Bitmap image = Render(MakePdf(), i % 2)) { }
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            int after = GetGuiResources(Process.GetCurrentProcess().Handle, 0);
            long memoryAfter = Process.GetCurrentProcess().PrivateMemorySize64;
            Check(after <= before + 4, "GDI growth " + before + " -> " + after);
            Console.WriteLine("  GDI handles: " + before + " -> " + after);
            Console.WriteLine("  Private memory after GC: " + memoryBefore / 1024 + " -> " + memoryAfter / 1024 + " KiB");
            for (int batch = 0; batch < 3; batch++)
            {
                for (int i = 0; i < 30; i++) using (Bitmap image = Render(MakePdf(), i % 2)) { }
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                Console.WriteLine("  Private memory batch " + (batch + 2) + ": " + Process.GetCurrentProcess().PrivateMemorySize64 / 1024 + " KiB");
            }
            Check(Process.GetCurrentProcess().PrivateMemorySize64 <= memoryAfter + 16L * 1024 * 1024, "PDF memory continues growing after warmup");
            Check(GetGuiResources(Process.GetCurrentProcess().Handle, 0) <= before + 4, "GDI growth after 120 pages");
        }

        private static void ViewerLifecycle()
        {
            using (Form form = new Form())
            using (ImageViewerControl image = new ImageViewerControl())
            using (TextViewerControl text = new TextViewerControl())
            {
                form.Controls.Add(image); form.Controls.Add(text); image.Size = text.Size = new Size(800, 600);
                string png = MakeImage(), txt = WriteText("view.txt", "abc", Encoding.UTF8);
                for (int i = 0; i < 50; i++) { image.Open(new List<string> { png }, 0); image.ClosePreview(); text.Open(new List<string> { txt }, 0); text.ClosePreview(); }
                image.Open(new List<string> { png }, 0);
                Pump(delegate { return Field(image, "image") != null; });
                image.Open(new List<string>(), 0);
                Check(Field(image, "image") == null, "empty open retained image");
                text.Open(new List<string> { txt }, 0);
                Pump(delegate { return !((bool)Field(text, "loading")); });
                RichTextBox box = (RichTextBox)Field(text, "textBox");
                Check(box.Text == "abc", "text content");
                object[] args = { new Message(), Keys.Left };
                Check(!(bool)Call(text, "ProcessCmdKey", args), "text cursor key intercepted");
                text.ClosePreview(); Check(box.Text.Length == 0, "closed text retained");
                image.ClosePreview();
            }
            Application.DoEvents();
        }

        private static void ViewerResourceContext()
        {
            using (Form form = new Form())
            using (ImageViewerControl image = new ImageViewerControl())
            using (TextViewerControl text = new TextViewerControl())
            using (ArchiveViewerControl archive = new ArchiveViewerControl())
            using (VideoPlayerControl video = new VideoPlayerControl())
            {
                form.Controls.Add(image); form.Controls.Add(text);
                form.Controls.Add(archive); form.Controls.Add(video);
                image.Size = text.Size = archive.Size = video.Size = new Size(800, 600);
                IntPtr handle = form.Handle;
                handle = image.Handle; handle = text.Handle; handle = archive.Handle; handle = video.Handle;

                string imagePath = MakeImage(), textPath = WriteText("context.txt", "abc", Encoding.UTF8);
                string archivePath = MakeZip("context.zip", null, new string[][] { new string[] { "a.txt", "a" } });
                string videoPath = Path.Combine(root, "context.mp4"); File.WriteAllBytes(videoPath, new byte[0]);

                string reported = null; Point point = Point.Empty;
                image.ResourceContextRequested += delegate(string path, Point at) { reported = path; point = at; };
                image.Open(new List<string> { imagePath }, 0);
                Pump(delegate { return Field(image, "image") != null; });
                Call(image, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, 17, 23, 0));
                Check(reported == imagePath && image.CurrentPath == imagePath, "image context path");
                Check(point == image.PointToScreen(new Point(17, 23)), "image context point");

                int textEvents = 0;
                text.ResourceContextRequested += delegate { textEvents++; };
                text.Open(new List<string> { textPath }, 0);
                Pump(delegate { return !(bool)Field(text, "loading"); });
                Call(text, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, 8, 8, 0));
                Check(textEvents == 1, "text viewer chrome did not report context");
                RichTextBox box = (RichTextBox)Field(text, "textBox");
                IntPtr boxHandle = box.Handle;
                typeof(Control).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(box, new object[] { new MouseEventArgs(MouseButtons.Right, 1, 8, 8, 0) });
                Check(textEvents == 1, "text body triggered resource menu");

                string archiveReported = null; Point archivePoint = Point.Empty;
                archive.ResourceContextRequested += delegate(string path, Point at) { archiveReported = path; archivePoint = at; };
                archive.Open(new List<string> { archivePath }, 0);
                Pump(delegate { return !(bool)Field(archive, "loading"); });
                ListView list = (ListView)Field(archive, "list");
                IntPtr listHandle = list.Handle;
                Point expected = list.PointToScreen(new Point(5, 7));
                typeof(Control).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(list, new object[] { new MouseEventArgs(MouseButtons.Right, 1, 5, 7, 0) });
                Check(archiveReported == archivePath && archive.CurrentPath == archivePath, "archive context path");
                Check(archivePoint == expected, "archive context must convert through list coordinates");

                Set(video, "paths", new List<string> { videoPath });
                Set(video, "index", 0);
                video.Visible = true;
                string videoReported = null;
                video.ResourceContextRequested += delegate(string path, Point at) { videoReported = path; };
                System.Windows.Forms.Timer pendingClick = (System.Windows.Forms.Timer)Field(video, "clickTimer");
                pendingClick.Start();
                Call(video, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, 30, 40, 0));
                Check(videoReported == videoPath && video.CurrentPath == videoPath, "video context path");
                Check(!pendingClick.Enabled, "right click left the delayed play/pause pending");
                Check(!video.Capture && !(bool)Field(video, "volDrag") && !(bool)Field(video, "seeking"),
                    "right click captured the mouse or started dragging");

                image.ClosePreview(); text.ClosePreview(); archive.ClosePreview();
            }
        }

        private static void ViewerRealMouseInput()
        {
            foreach (int dpi in new int[] { 96, 144 })
            {
                using (DpiAwareForm form = new DpiAwareForm())
                using (TextViewerControl text = new TextViewerControl())
                {
                    form.FormBorderStyle = FormBorderStyle.FixedSingle;
                    form.StartPosition = FormStartPosition.Manual;
                    form.ShowInTaskbar = false;
                    form.TopMost = true;
                    form.ClientSize = new Size(800, 600);
                    text.Dock = DockStyle.Fill;
                    form.Controls.Add(text);
                    IntPtr handle = form.Handle;
                    typeof(DpiAwareForm).GetMethod("InitializeDpiScaling", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(form, null);
                    SetTestDpi(form, dpi, new Rectangle(40, 40, DpiHelper.Scale(800, dpi), DpiHelper.Scale(600, dpi)));
                    form.Show();
                    form.Activate();
                    SetForegroundWindow(form.Handle);
                    DrainFor(200);

                    string path = WriteText("real-mouse-" + dpi + ".txt", "first line\nsecond line", Encoding.UTF8);
                    int events = 0;
                    text.ResourceContextRequested += delegate { events++; };
                    text.Open(new List<string> { path }, 0);
                    Pump(delegate { return !(bool)Field(text, "loading"); });
                    RichTextBox box = (RichTextBox)Field(text, "textBox");
                    Check(Shown(box), "text body is not visible at " + dpi + " dpi");

                    Point body = box.PointToScreen(new Point(Math.Max(2, box.ClientSize.Width / 4), 18));
                    bool nativeMenu;
                    Check(WindowFromPoint(body) == box.Handle,
                        "real right click did not hit the text body at " + dpi + " dpi");
                    // WinForms RichTextBox 默认没有菜单；若后续附加 ContextMenuStrip，正文仍由子窗口自己处理。
                    Check(box.ContextMenuStrip == null, "text body gained an unexpected context menu in the fixture");
                    RealRightClick(form, body, out nativeMenu);
                    Check(events == 0, "real right click on text body triggered the resource menu at " + dpi + " dpi");

                    Point chrome = text.PointToScreen(new Point(8, 8));
                    Check(WindowFromPoint(chrome) == text.Handle,
                        "real right click did not hit the text chrome at " + dpi + " dpi");
                    RealRightClick(form, chrome, out nativeMenu);
                    Check(events == 1, "real right click on text chrome did not report the resource at " + dpi + " dpi");
                    Check(!nativeMenu, "text chrome opened the native text menu at " + dpi + " dpi");
                    text.ClosePreview();
                }

                using (DpiAwareForm form = new DpiAwareForm())
                using (VideoPlayerControl video = new VideoPlayerControl())
                {
                    form.FormBorderStyle = FormBorderStyle.FixedSingle;
                    form.StartPosition = FormStartPosition.Manual;
                    form.ShowInTaskbar = false;
                    form.TopMost = true;
                    form.ClientSize = new Size(800, 600);
                    video.Dock = DockStyle.Fill;
                    video.Visible = true;
                    form.Controls.Add(video);
                    IntPtr handle = form.Handle;
                    typeof(DpiAwareForm).GetMethod("InitializeDpiScaling", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(form, null);
                    SetTestDpi(form, dpi, new Rectangle(40, 40, DpiHelper.Scale(800, dpi), DpiHelper.Scale(600, dpi)));
                    form.Show();
                    form.Activate();
                    SetForegroundWindow(form.Handle);
                    DrainFor(200);

                    string path = Path.Combine(root, "real-mouse-" + dpi + ".mp4");
                    File.WriteAllBytes(path, new byte[0]);
                    Set(video, "paths", new List<string> { path });
                    Set(video, "index", 0);
                    Type hostType = typeof(VideoPlayerControl).GetNestedType("VideoHost", BindingFlags.NonPublic);
                    Control host = (Control)Activator.CreateInstance(hostType, true);
                    video.Controls.Add(host);
                    host.Bounds = (Rectangle)typeof(VideoPlayerControl)
                        .GetProperty("VideoArea", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(video, null);
                    host.Visible = true;
                    IntPtr hostHandle = host.Handle;
                    Check((GetWindowLongPtr(hostHandle, -16).ToInt64() & 0x08000000) != 0,
                        "video render host is not disabled at " + dpi + " dpi");

                    int events = 0;
                    video.ResourceContextRequested += delegate { events++; };
                    System.Windows.Forms.Timer pendingClick = (System.Windows.Forms.Timer)Field(video, "clickTimer");
                    pendingClick.Start();
                    Point inside = host.PointToScreen(new Point(Math.Max(2, host.ClientSize.Width / 2), Math.Max(2, host.ClientSize.Height / 2)));
                    Check(WindowFromPoint(inside) != hostHandle,
                        "disabled video host still receives hit testing at " + dpi + " dpi");
                    bool nativeMenu;
                    RealRightClick(form, inside, out nativeMenu);
                    Check(events == 1, "real right click did not pass through the disabled video host at " + dpi + " dpi");
                    Check(!pendingClick.Enabled, "video right click left a delayed play/pause at " + dpi + " dpi");
                    Check(!video.Capture && !(bool)Field(video, "volDrag") && !(bool)Field(video, "seeking"),
                        "video right click captured the mouse or started dragging at " + dpi + " dpi");
                    Check(!nativeMenu, "video host opened a native menu at " + dpi + " dpi");
                    host.Visible = false;
                }
            }
        }

        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int VK_ESCAPE = 0x1B;
        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int dx, dy;
            public uint mouseData, flags, time;
            public UIntPtr extraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint type;
            public MouseInput mouse;
        }

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll")]
        private static extern bool EndMenu();

        private static void SetTestDpi(Form form, int dpi, Rectangle bounds)
        {
            IntPtr rect = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.Copy(new int[] { bounds.Left, bounds.Top, bounds.Right, bounds.Bottom }, 0, rect, 4);
                Message message = Message.Create(form.Handle, WM_DPICHANGED, new IntPtr(dpi | (dpi << 16)), rect);
                typeof(DpiAwareForm).GetMethod("WndProc", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(form, new object[] { message });
            }
            finally { Marshal.FreeHGlobal(rect); }
        }

        private static void DrainFor(int milliseconds)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static IntPtr FindNativeMenu()
        {
            uint processId = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr window, IntPtr parameter)
            {
                uint owner;
                GetWindowThreadProcessId(window, out owner);
                if (owner != processId || !IsWindowVisible(window)) return true;
                StringBuilder name = new StringBuilder(32);
                GetClassName(window, name, name.Capacity);
                if (name.ToString() != "#32768") return true;
                found = window;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static void RealRightClick(Form form, Point screen, out bool nativeMenu)
        {
            Point previous = Cursor.Position;
            bool seen = false;
            using (System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 20 })
            {
                watch.Tick += delegate
                {
                    IntPtr menu = FindNativeMenu();
                    if (menu == IntPtr.Zero) return;
                    seen = true;
                    EndMenu();
                };
                watch.Start();
                try
                {
                    form.TopMost = true;
                    form.Activate();
                    SetForegroundWindow(form.Handle);
                    DrainFor(100);
                    bool moved = SetCursorPos(screen.X, screen.Y);
                    Thread.Sleep(30);
                    IntPtr hit = WindowFromPoint(screen);
                    Control target = Control.FromHandle(hit);
                    Check(target != null && target.FindForm() == form, "right-click target is outside the test window");
                    if (moved)
                    {
                        Check(Cursor.Position == screen, "cursor moved away from the test window");
                        Input[] inputs = new Input[2];
                        inputs[0].type = inputs[1].type = INPUT_MOUSE;
                        inputs[0].mouse.flags = MOUSEEVENTF_RIGHTDOWN;
                        inputs[1].mouse.flags = MOUSEEVENTF_RIGHTUP;
                        Check(SendInput(2, inputs, Marshal.SizeOf(typeof(Input))) == 2,
                            "SendInput did not deliver the real right click");
                    }
                    else
                    {
                        // 受限桌面不能定位系统指针，绝不能在用户当前鼠标位置发送点击。
                        Console.WriteLine("  skipped: real pointer unavailable; testing right-click messages on the hit window");
                        Point p = target.PointToClient(screen);
                        IntPtr pos = new IntPtr((p.Y << 16) | (p.X & 0xffff));
                        SendMessage(hit, 0x0204, (IntPtr)2, pos);   // WM_RBUTTONDOWN, MK_RBUTTON
                        SendMessage(hit, 0x0205, IntPtr.Zero, pos); // WM_RBUTTONUP
                    }
                    DrainFor(800);
                    IntPtr remaining = FindNativeMenu();
                    if (remaining != IntPtr.Zero) { seen = true; EndMenu(); DrainFor(100); }
                }
                finally
                {
                    watch.Stop();
                    SetCursorPos(previous.X, previous.Y);
                }
            }
            nativeMenu = seen;
        }
        // 窗体未显示时 Control.Visible 恒为 false，读取控件自身的可见标志
        private static bool Shown(Control control)
        { return (bool)typeof(Control).GetMethod("GetState", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(control, new object[] { 2 }); }
        private static string RenderedText(string markdown)
        {
            using (RichTextBox box = new RichTextBox())
            {
                box.Rtf = MarkdownRtf.Render(markdown, 9000);
                return box.Text;
            }
        }
        private static void MarkdownLiterals()
        {
            const string literal = "A<!-- keep -->B";
            foreach (string code in new string[] { "```html\n" + literal + "\n```", "`" + literal + "`", "    " + literal })
                Check(RenderedText(code).Contains(literal), "comment removed from code: " + code);
            string blocks = RenderedText("```\n<!--\n```\n\nVisible paragraph\n\n```\n-->\n```");
            Check(blocks.Contains("Visible paragraph") && blocks.Contains("<!--") && blocks.Contains("-->"), "comment crossed code blocks");
            Check(RenderedText("> ```\n> " + literal + "\n> ```").Contains(literal), "comment removed inside quoted code");
            Check(RenderedText(">     " + literal).Contains(literal), "comment removed inside quoted indent");
            Check(RenderedText("a" + new string('\\', 3) + "\nb").Contains("a\\\nb"), "escaped slash before hard break");
            Check(RenderedText("A<!-- hidden\ntext -->B").Contains("AB"), "prose comment visible");
            string list = RenderedText("- One\n    <!-- hidden -->\n    Two\n    `<!-- shown -->`");
            Check(!list.Contains("hidden") && list.Contains("Two") && list.Contains("<!-- shown -->"), "indented list comment treated as code");
            foreach (string prefix in new[] { "prose\n    ", "prose\n\t", "- item\n\n    ", "> prose\n>     " })
                Check(RenderedText(prefix + "A<!-- hidden -->B").Contains("AB"), "comment leaked on continuation: " + prefix);
            Check(!RenderedText("prose\n    <!-- a -->\n    <!-- b -->\n    tail").Contains("<!--"), "consecutive comments leaked");
            Check(RenderedText("prose\n\n    " + literal).Contains(literal), "code after paragraph lost comment");
            Check(RenderedText("# title\n    " + literal).Contains(literal), "code after heading lost comment");
            Check(RenderedText("|a|\n|-|\n|b|\n    " + literal).Contains(literal), "code after table lost comment");
            Check(RenderedText("    example\n    - " + literal).Contains(literal), "code line treated as a list continuation");
            Check(RenderedText(@"C:\docs\").Contains(@"C:\docs\"), "trailing slash dropped");
            Check(!RenderedText("a\\\nb").Contains("\\"), "hard break displayed literally");
            string wide = new StringBuilder().Insert(0, "|x", 32) + "|last|\n" + new StringBuilder().Insert(0, "|--", 33) + "|\n|row|";
            Check(RenderedText(wide).Contains("last"), "column 33 lost");
            string sparse = new StringBuilder().Insert(0, "|x", 16) + "|\n" + new StringBuilder().Insert(0, "|--", 16)
                + "|\n" + new StringBuilder().Insert(0, "|\n", 2048) + "|tail|";
            string rtf = MarkdownRtf.Render(sparse, 14000);
            Check(rtf.Contains("tail") && rtf.Length < 100000, "sparse table expanded or lost data: " + rtf.Length);
        }
        private static void MarkdownHostile()
        {
            Stopwatch watch = Stopwatch.StartNew();
            // 每层引用/链接都会递归：没有上限时这些输入会把调用栈压穿，进程直接退出。
            string quotes = new string('>', 100000) + " deep";
            Check(MarkdownRtf.Render(quotes, 9000).Contains("deep"), "deep quote lost its text");
            StringBuilder links = new StringBuilder();
            for (int i = 0; i < 20000; i++) links.Append('[');
            links.Append("core");
            for (int i = 0; i < 20000; i++) links.Append("](u)");
            Check(MarkdownRtf.Render(links.ToString(), 9000).Contains("core"), "deep link lost its text");
            StringBuilder nested = new StringBuilder();   // 不超过长度上限，专门走嵌套深度上限
            for (int i = 0; i < 1000; i++) nested.Append('[');
            nested.Append("mid");
            for (int i = 0; i < 1000; i++) nested.Append("](u)");
            Check(nested.Length < MarkdownRtf.MaxInlineLength && MarkdownRtf.Render(nested.ToString(), 9000).Contains("mid"), "nested link lost its text");
            StringBuilder lines = new StringBuilder();
            for (int depth = 1; depth <= MarkdownRtf.MaxBlockDepth + 8; depth++)
                lines.Append(new string('>', depth)).Append(" level").Append(depth).Append('\n');
            Check(MarkdownRtf.Render(lines.ToString(), 9000).Contains("level" + (MarkdownRtf.MaxBlockDepth + 8)), "text beyond depth limit dropped");
            // 未闭合的起始符：每个都会扫描到行尾，超长段落必须跳过行内解析。
            StringBuilder emphasis = new StringBuilder();
            for (int i = 0; i < 30000; i++) emphasis.Append("*a [b ");
            MarkdownRtf.Render(emphasis.ToString(), 9000);
            string spaces = new string(' ', 5000);
            Check(MarkdownRtf.Render("|a|\n" + spaces + "-" + spaces + "x", 9000).Contains("x"), "invalid delimiter lost text");
            Stopwatch heading = Stopwatch.StartNew();
            string padded = "# a" + new string(' ', 12000) + "z ###\n<!-- comment -->";
            Check(MarkdownRtf.Render(padded, 9000).Contains("z\\par") && heading.ElapsedMilliseconds < 1000,
                "long heading incorrect or slow: " + heading.ElapsedMilliseconds + " ms");
            string unmatched = new string('[', MarkdownRtf.MaxInlineLength - 10) + "[x](u)";
            string many = new StringBuilder().Insert(0, unmatched + "\n", 16).ToString();
            Stopwatch scan = Stopwatch.StartNew();
            string rendered = MarkdownRtf.Render(many, 9000);
            Check(rendered.Contains(@"[{\cf2\ul x}") && scan.ElapsedMilliseconds < 1000,
                "unmatched brackets lost inner link or slow: " + scan.ElapsedMilliseconds + " ms");
            foreach (string repeated in new[] { "#\n", "- x\n" })
            {
                string source = new StringBuilder().Insert(0, repeated, 60000) + "tail {ok}";
                string fallback = MarkdownRtf.Render(source, 9000);
                Check(fallback.Length < source.Length * 4 && fallback.Contains(repeated.TrimEnd() + @"\par ") && fallback.Contains(@"tail \{ok\}")
                    && !fallback.Contains(@"\cellx"), "large document did not preserve bounded raw text: " + fallback.Length);
            }
            Expect<InvalidOperationException>(delegate { MarkdownRtf.Render(new string('中', 420000), 9000); });
            string continuation = new StringBuilder().Insert(0, "x\n", 100000) + "收尾";
            foreach (string input in new string[] { "- start\n" + continuation, continuation + "\n===" })
                Check(MarkdownRtf.Render(input, 9000).Contains("x x x"), "soft line joins lost spaces");
            Check(watch.ElapsedMilliseconds < 8000, "hostile markdown took " + watch.ElapsedMilliseconds + " ms");
            using (CancellationTokenSource cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                bool canceled = false;
                try { MarkdownRtf.Render("# a\n\nb\n", 9000, cancel.Token); }
                catch (OperationCanceledException) { canceled = true; }
                Check(canceled, "markdown render ignored cancellation");
            }
        }

        private static void MarkdownRendering()
        {
            string text = RenderedText("# 标题 #\n\n**粗体** *斜体* ~~删除~~ `a{b}\\c` [链接](http://x) ![图](a.png)\n"
                + "- 项目\n  - [x] 完成\n1. 第一\n2. 第二\n\n> 引用\n\n| 列A | 列B |\n|:--|--:|\n| 1 | `x|y` |\n\n"
                + "```\ncode {block}\n```\n\n---\nsnake_case_name \\*星号\\* <!-- 注释 -->\n");
            foreach (string expected in new string[] { "标题", "粗体", "斜体", "删除", "a{b}\\c", "链接", "[图片：图]", "项目", "\u2611",
                "1.", "2.", "第二", "引用", "列A", "列B", "x|y", "code {block}", "snake_case_name", "*星号*" })
                Check(text.Contains(expected), "missing rendered text: " + expected);
            foreach (string syntax in new string[] { "# ", "**", "~~", "`", "](", "```", "<!--", "|:--" })
                Check(!text.Contains(syntax), "markdown syntax leaked: " + syntax);
            Check(RenderedText("plain <b>html</b> 1 < 2 * 3").Contains("plain <b>html</b> 1 < 2 * 3"), "unsupported text altered");
            Check(RenderedText("## title#\n### hash ###  \n####### plain").Contains("title#"), "literal trailing hash lost");
            Check(RenderedText(@"[a\]b](u(v)) [ok](url) [oops](unfinished").Contains("a]b ok [oops](unfinished"), "bracket pairing changed");
            Check(RenderedText(string.Empty) != null && RenderedText("\uD83D\uDE00 emoji").Contains("\uD83D\uDE00"), "surrogates");
            Stopwatch elapsed = Stopwatch.StartNew();
            StringBuilder large = new StringBuilder();
            while (large.Length < TextPreview.MaxCharacters)
                large.Append("## 小节\n\n段落 **加粗** `代码` [链接](u) <https://a.b> 文本 *强调* _下划线_\n- 列表项\n\n");
            string rtf = MarkdownRtf.Render(large.ToString(), 9000);
            Check(rtf.Contains(@"\cellx") && rtf.Contains(@"\ul "), "ordinary 256K markdown lost formatting");
            string section = "## title\n\n**bold**\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```\ncode\n```\n\n";
            string mixed = new StringBuilder().Insert(0, section, TextPreview.MaxCharacters / section.Length) + "tail";
            string compact = MarkdownRtf.Render(mixed, 9000);
            Check(compact.Contains(@"{\b bold}") && compact.Contains("| 1 | 2 |") && compact.Contains("tail"),
                "dense tables lost ordinary formatting or content");
            Console.WriteLine("  256K markdown -> RTF: " + elapsed.ElapsedMilliseconds + " ms, " + rtf.Length / 1024 + " KiB");
            Check(elapsed.ElapsedMilliseconds < 3000, "markdown render too slow");
        }
        private static void MarkdownViewSwitch()
        {
            using (Form form = new Form())
            using (TextViewerControl viewer = new TextViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(800, 600);
                IntPtr handle = form.Handle; handle = viewer.Handle;
                RichTextBox text = (RichTextBox)Field(viewer, "textBox"), markdown = (RichTextBox)Field(viewer, "markdownBox");
                string md = WriteText("note.md", "# 标题\n\n正文", new UTF8Encoding(false));
                viewer.Open(new List<string> { md }, 0);
                Pump(delegate { return !((bool)Field(viewer, "loading")); });
                Check(Shown(markdown) && !Shown(text) && markdown.Text.Contains("标题") && !markdown.Text.Contains("#"), "markdown preview default");
                Call(viewer, "SetMarkdownView", false);
                Check(Shown(text) && !Shown(markdown) && !text.ReadOnly && text.Text.StartsWith("# 标题"), "plain text view");
                text.Select(text.TextLength, 0); text.SelectedText = "\n\n**新增**";
                Check((bool)Field(viewer, "dirty") && Shown((Control)Field(viewer, "saveButton")), "edit not tracked");
                Call(viewer, "SetMarkdownView", true);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check(markdown.Text.Contains("新增") && !markdown.Text.Contains("**"), "preview missed live edit");
                Call(viewer, "SetMarkdownView", false);
                Check(text.Text.EndsWith("**新增**") && (bool)Field(viewer, "dirty"), "edit lost across view switch");
                Check((bool)Call(viewer, "Save"), "save failed");
                Check(File.ReadAllText(md) == "# 标题\n\n正文\n\n**新增**", "markdown saved content");
                string txt = WriteText("plain.txt", "abc", Encoding.UTF8);
                viewer.Open(new List<string> { txt }, 0);
                Pump(delegate { return !((bool)Field(viewer, "loading")); });
                Check(Shown(text) && !Shown(markdown) && !text.ReadOnly && ((Rectangle)Field(viewer, "markdownTabRect")).IsEmpty, "plain text has md switch");
                // 程序加载与重新打开不应产生未保存状态（否则关闭时会弹窗阻塞）
                Check(!(bool)Field(viewer, "dirty") && viewer.ConfirmLeave(), "load marked dirty");
                StringBuilder large = new StringBuilder();
                while (large.Length < TextPreview.MaxCharacters)
                    large.Append("## 小节\n\n段落 **加粗** `代码`\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```\ncode\n```\n\n");
                string big = WriteText("big.md", large.ToString(), new UTF8Encoding(false));
                Call(viewer, "SetMarkdownView", true);
                Check(!(bool)Field(viewer, "showMarkdown"), "view switch applied without markdown file");
                Set(viewer, "showMarkdown", true);
                Stopwatch elapsed = Stopwatch.StartNew();
                viewer.Open(new List<string> { big }, 0);
                Pump(delegate { return !((bool)Field(viewer, "loading")); });
                Console.WriteLine("  256K markdown preview load/display: " + elapsed.ElapsedMilliseconds + " ms");
                Check(markdown.TextLength > 0, "large markdown preview empty");
                string resizeMd = WriteText("resize.md", "# 标题\n\n正文", new UTF8Encoding(false));
                viewer.Open(new List<string> { resizeMd }, 0);
                Pump(delegate { return !((bool)Field(viewer, "loading")); });
                int renderedWidth = (int)Field(viewer, "renderedWidth");
                viewer.Width -= 180;
                Check(PumpUntil(delegate { return (int)Field(viewer, "renderedWidth") != renderedWidth; }, 10000),
                    "markdown resize render did not finish");
                Check(markdown.Text.Contains("标题"), "markdown resize lost content");
                viewer.ClosePreview();
            }
        }
        private static void DocumentInteraction()
        {
            using (Form form = new Form())
            using (TextViewerControl viewer = new TextViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(740, 480);
                string path = WriteText("edit & switch.md", "# Hello", Encoding.UTF8);
                viewer.Open(new List<string> { path, path }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Call(viewer, "LayoutChrome");
                Rectangle tab = (Rectangle)Field(viewer, "plainTabRect");
                MouseEventArgs down = new MouseEventArgs(MouseButtons.Left, 1, tab.X + 4, tab.Y + 4, 0);
                Call(viewer, "OnMouseDown", down);
                Call(viewer, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                Check((bool)Field(viewer, "showMarkdown"), "dragging off tab still switched");
                viewer.Width -= 100;
                Call(viewer, "RenderMarkdown", true);
                down = new MouseEventArgs(MouseButtons.Left, 1, down.X - 100, down.Y, 0);
                Call(viewer, "OnMouseDown", down);
                Call(viewer, "OnMouseUp", down);
                RichTextBox text = (RichTextBox)Field(viewer, "textBox"), preview = (RichTextBox)Field(viewer, "markdownBox");
                Check(Shown(text), "tab click ignored");
                text.Select(text.TextLength, 0); text.SelectedText = "!"; text.Undo();
                Check(text.Text == "# Hello" && !(bool)Field(viewer, "dirty") && !Shown((Control)Field(viewer, "saveButton")), "undo still dirty");
                text.AppendText(" latest");
                Call(viewer, "SetMarkdownView", true);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check(preview.Text.Contains("latest") && Field(viewer, "editVersion").Equals(Field(viewer, "renderedVersion")), "stale rescale result");
                Call(viewer, "SetMarkdownView", false);
                text.Text = "# Hello";
                Call(viewer, "SetMarkdownView", true);
                viewer.ClosePreview();
                Application.DoEvents();
                Check(viewer.CurrentPath == null && preview.TextLength == 0, "late preview after close");
            }
        }
        private static void TextEditingBoundaries()
        {
            using (Form form = new Form())
            using (TextViewerControl viewer = new TextViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(740, 480);
                RichTextBox text = (RichTextBox)Field(viewer, "textBox");
                IntPtr handle = text.Handle;
                foreach (char c in new[] { '\u2028', '\u2029', '\uFFFC', '\u3000' })
                {
                    string original = "{\"key\":\"a" + c + "b\"}";
                    string path = WriteText("literal.json", original, new UTF8Encoding(false));
                    viewer.Open(new List<string> { path }, 0);
                    Pump(delegate { return !(bool)Field(viewer, "loading"); });
                    Check(text.ReadOnly == (text.Text != original), "lossy editor enabled for " + ((int)c).ToString("X4"));
                    Check((bool)Call(viewer, "Save") && File.ReadAllText(path) == original, "clean save altered source");
                }
                string row = new StringBuilder().Insert(0, "|h", 13) + "|";
                string md = WriteText("resize-threshold.md", row + "\n" + new StringBuilder().Insert(0, "|--", 13) + "|\n" + row, Encoding.UTF8);
                int dpi = DpiHelper.ForControl(viewer);
                viewer.Width += DpiHelper.Scale(510, dpi) - (int)Call(viewer, "MarkdownWidth");
                viewer.Open(new List<string> { md }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                RichTextBox preview = (RichTextBox)Field(viewer, "markdownBox");
                Check(preview.Text.Contains("|--"), "narrow table not shown in full");
                foreach (int width in new[] { 530, 510 })
                {
                    viewer.Width += DpiHelper.Scale(width, dpi) - (int)Call(viewer, "MarkdownWidth");
                    Check(PumpUntil(delegate { return preview.Text.Contains("|--") == (width < 520); }, 2500), "stale table at " + width);
                }
            }
        }
        private static void TextSaving()
        {
            using (Form form = new Form())
            using (TextViewerControl viewer = new TextViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(800, 600);
                IntPtr handle = form.Handle; handle = viewer.Handle;
                RichTextBox text = (RichTextBox)Field(viewer, "textBox");
                Encoding[] encodings = { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.Default };
                foreach (Encoding encoding in encodings)
                    foreach (string newline in new string[] { "\r\n", "\n" })
                    {
                        string path = WriteText("save.txt", "第一行" + newline + "second", encoding);
                        viewer.Open(new List<string> { path }, 0);
                        Pump(delegate { return !((bool)Field(viewer, "loading")); });
                        text.Select(text.TextLength, 0); text.SelectedText = "\nthird";
                        Check((bool)Call(viewer, "Save"), "save failed: " + encoding.WebName);
                        byte[] expected = Concat(encoding.GetPreamble(), encoding.GetBytes("第一行" + newline + "second" + newline + "third"));
                        Check(Convert.ToBase64String(File.ReadAllBytes(path)) == Convert.ToBase64String(expected),
                            "bytes differ: " + encoding.WebName + " " + (newline == "\n" ? "LF" : "CRLF"));
                        Check(!(bool)Field(viewer, "dirty") && !Shown((Control)Field(viewer, "saveButton")), "saved state");
                    }
                Check(Directory.GetFiles(root, ".am-*").Length == 0, "temporary file left behind");
                string truncatedPath = WriteText("huge.txt", new string('x', TextPreview.MaxCharacters + 1), new UTF8Encoding(false));
                viewer.Open(new List<string> { truncatedPath }, 0);
                Pump(delegate { return !((bool)Field(viewer, "loading")); });
                Check(text.ReadOnly, "truncated text editable");
                viewer.ClosePreview();
            }
            if (Encoding.Default.IsSingleByte || Encoding.Default.CodePage == 936)
            {
                string legacy = WriteText("legacy.txt", "abc", Encoding.Default);
                Expect<EncoderFallbackException>(delegate { TextPreview.Write(legacy, "\uD83D\uDE00", Encoding.Default); });
                Check(File.ReadAllText(legacy, Encoding.Default) == "abc", "failed write changed file");
            }
        }
        private static void TextPublishSafety()
        {
            string path = WriteText("publish.txt", "first", new UTF8Encoding(false));
            TextPreview preview = TextPreview.Read(path, CancellationToken.None);
            DateTime original = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, "other");
            File.SetLastWriteTimeUtc(path, original);
            Expect<TextPreview.ChangedException>(delegate { TextPreview.WriteChecked(path, "edited", preview.Encoding, preview.Version, CancellationToken.None); });
            Check(File.ReadAllText(path) == "other", "same-size concurrent edit overwritten");
            preview = TextPreview.Read(path, CancellationToken.None);
            File.Move(path, path + ".old");
            File.WriteAllText(path, "other");
            File.SetLastWriteTimeUtc(path, original);
            Expect<TextPreview.ChangedException>(delegate { TextPreview.WriteChecked(path, "edited", preview.Encoding, preview.Version, CancellationToken.None); });
            Expect<TextPreview.ChangedException>(delegate { TextPreview.WriteChecked(path, "new", preview.Encoding, null, CancellationToken.None); });
            Check(File.ReadAllText(path) == "other", "replacement not preserved");
            string missing = Path.Combine(root, "cancelled.txt");
            Expect<OperationCanceledException>(delegate { TextPreview.WriteChecked(missing, "body", preview.Encoding, null, new CancellationToken(true)); });
            Check(!File.Exists(missing) && Directory.GetFiles(root, ".am-*").Length == 0, "partial target or temp after failure");
            TextPreview.FileVersion saved = TextPreview.WriteChecked(missing, "ok", preview.Encoding, null, CancellationToken.None);
            Check(saved.Identity == FileImport.Identity(missing) && File.ReadAllText(missing) == "ok", "published identity mismatch");
            // 复查结束到系统替换之间，外部程序刚好又写了一次：不能清理掉这份冲突副本。
            string staging = WriteText("stage.txt", "next", preview.Encoding), backup = missing + ".conflict";
            File.WriteAllText(missing, "newer");
            Expect<IOException>(delegate { TextPreview.ReplaceChecked(staging, missing, backup, saved); });
            Check(File.ReadAllText(backup) == "newer" && File.ReadAllText(missing) == "next", "late external write lost");
        }
        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length); Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string link, string source, IntPtr security);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]   // CreateSymbolicLink 返回单字节 BOOLEAN，失败时高位不保证为零
        private static extern bool CreateSymbolicLink(string link, string target, int flags);

        /// <summary>链接感知保存：硬链接就地重写、符号链接写到最终目标、原文件缺失时直接落位（另存为）。</summary>
        private static void TextLinks()
        {
            // 硬链接：就地重写，其它名字同步看到新内容
            string original = WriteText("link-src.txt", "old", new UTF8Encoding(false));
            string second = Path.Combine(root, "link-second.txt");
            if (!CreateHardLink(second, original, IntPtr.Zero)) throw new Exception("hardlink fixture failed: " + Marshal.GetLastWin32Error());
            TextPreview.Write(second, "new", new UTF8Encoding(false));
            Check(File.ReadAllText(original) == "new", "hardlink broken by save");
            Check(File.ReadAllText(second) == "new", "hardlink source not updated");
            Check(Directory.GetFiles(root, ".am-*").Length == 0, "in-place save left backup");
            // 符号链接：写入解析到最终目标，链接本身保留
            string linkTarget = WriteText("link-target.txt", "old", new UTF8Encoding(false));
            string sym = Path.Combine(root, "link-sym.txt");
            // flags：0 = 文件符号链接；2 = 允许非管理员（开发者模式）
            if (CreateSymbolicLink(sym, linkTarget, 0) || CreateSymbolicLink(sym, linkTarget, 2))
            {
                TextPreview.Write(sym, "new", new UTF8Encoding(false));
                Check(File.ReadAllText(linkTarget) == "new", "symlink target not updated");
                Check((File.GetAttributes(sym) & FileAttributes.ReparsePoint) != 0, "symlink replaced by a regular file");
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 1314 && error != 5) throw new Exception("symlink fixture failed: " + error);
                Console.WriteLine("  skipped: symbolic link creation not permitted (Win32 " + error + ")");
            }
            // 原文件不存在：直接落位（供查看器「另存为」使用）
            string missing = Path.Combine(root, "missing.txt");
            TextPreview.Write(missing, "created", new UTF8Encoding(false));
            Check(File.ReadAllText(missing) == "created", "write to missing path failed");
        }
        private static void PdfFirstPageTimeout()
        {
            using (ImageViewerControl viewer = new ImageViewerControl())
            using (ManualResetEvent started = new ManualResetEvent(false))
            {
                string pdf = MakePdf(), next = MakeImage();
                viewer.Open(new List<string> { pdf, next }, 0);
                // 用可控的慢任务替换后台读取，不依赖网络共享或云文件。
                PreviewLoader<Image> loader = (PreviewLoader<Image>)Field(viewer, "loader");
                bool stale = false;
                int cancelled = 0;
                loader.Load(delegate(CancellationToken token)
                {
                    started.Set();
                    if (token.WaitHandle.WaitOne(5000)) Interlocked.Exchange(ref cancelled, 1);
                    return new Bitmap(1, 1);
                }, delegate(Image result, Exception error) { stale = true; if (result != null) result.Dispose(); });
                Check(started.WaitOne(5000), "slow PDF did not start");
                Call(viewer, "Next");
                Check(viewer.CurrentPath == pdf, "skipped pending first page");
                System.Windows.Forms.Timer deadline = (System.Windows.Forms.Timer)Field(viewer, "pdfLoadTimer");
                Check(deadline.Enabled && deadline.Interval == 15000, "missing first-page deadline");
                deadline.Interval = 40;
                Check(PumpUntil(delegate { return (bool)Field(viewer, "loadFailed"); }, 2000), "PDF timeout did not unlock navigation");
                Check(!deadline.Enabled && viewer.CurrentPath == pdf && ((string)Field(viewer, "failureText")).Contains("15 秒"), "timeout auto-advanced or hid the error");
                Check(PumpUntil(delegate { return Volatile.Read(ref cancelled) == 1; }, 1000), "timeout did not cancel the worker before navigation");
                Call(viewer, "Next");
                Check(PumpUntil(delegate { return Field(viewer, "image") != null; }, 3000), "next image stalled after PDF timeout");
                Check(viewer.CurrentPath == next && !stale, "late PDF result replaced the next file");
                viewer.Open(new List<string> { pdf }, 0);
                viewer.ClosePreview();
                Check(!deadline.Enabled, "closed preview retained the PDF deadline");
            }
        }

        private static void PdfToolbarDpi()
        {
            using (DpiAwareForm form = new DpiAwareForm())
            using (ImageViewerControl viewer = new ImageViewerControl())
            {
                form.Controls.Add(viewer);
                foreach (int dpi in new[] { 96, 144, 192 })
                {
                    SetTestDpi(form, dpi, new Rectangle(10, 10, 960, 560));
                    viewer.Size = new Size(DpiHelper.Scale(584, dpi), DpiHelper.Scale(472, dpi));
                    Call(viewer, "LayoutChrome");
                    foreach (int id in new[] { 0, 1, 3, 4 })
                    {
                        Rectangle button = (Rectangle)Field(viewer, id == 0 ? "prevRect" : id == 1 ? "zoomOutRect" : id == 3 ? "zoomInRect" : "nextRect");
                        using (Bitmap frame = new Bitmap(button.Width, button.Height))
                        using (Graphics g = Graphics.FromImage(frame))
                        {
                            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                            Call(viewer, "DrawPillBtn", g, new Rectangle(Point.Empty, button.Size), id, false);
                            bool arrow = id == 0 || id == 4;
                            int min = int.MaxValue, max = -1;
                            for (int y = 0; y < frame.Height; y++)
                            for (int x = 0; x < frame.Width; x++)
                            {
                                if (frame.GetPixel(x, y).A < 128) continue;
                                int axis = arrow ? y : x;
                                min = Math.Min(min, axis); max = Math.Max(max, axis);
                            }
                            int span = DpiHelper.Scale(arrow ? 14 : 12, dpi);
                            Check(Math.Abs(max - min + 1 - span) <= 2, "PDF icon " + id + " did not scale at " + dpi + " DPI");
                        }
                    }
                }
            }
        }

        private static void ViewerNavigation()
        {
            using (ImageViewerControl viewer = new ImageViewerControl())
            {
                viewer.Size = new Size(800, 600);
                string missing = Path.Combine(root, "missing.pdf");
                viewer.Open(new List<string> { MakePdf(), missing }, 0);
                Call(viewer, "Next");
                Check(viewer.CurrentPath == MakePdf(), "next skipped loading PDF");
                Call(viewer, "Prev");
                Check(viewer.CurrentPath == MakePdf(), "navigated away before PDF page count was known");
                Pump(delegate { return Field(viewer, "image") != null || (bool)Field(viewer, "loadFailed"); });
                Check((int)Field(viewer, "pdfPages") == 2, "PDF not loaded");
                Check(!((System.Windows.Forms.Timer)Field(viewer, "pdfLoadTimer")).Enabled, "loaded PDF retained the deadline");
                Set(viewer, "zoomFactor", 4F);
                Set(viewer, "pan", new PointF(10000, -10000)); Call(viewer, "ClampPan");
                PointF pan = (PointF)Field(viewer, "pan"); Check(pan.X > 0 && pan.Y < 0, "pan constrained to one side");
                Call(viewer, "LayoutChrome");
                foreach (string direction in new[] { "Next", "Prev" })
                {
                    Call(viewer, direction); Pump(delegate { return Field(viewer, "image") != null; });
                    Check((int)Field(viewer, "pdfPage") == (direction == "Next" ? 1 : 0), "wrong PDF page");
                    Check((float)Field(viewer, "zoomFactor") == 4F, "PDF page turn lost zoom");
                    RectangleF page = (RectangleF)Call(viewer, "ImageDestRect");
                    Rectangle canvas = (Rectangle)Field(viewer, "canvasRect");
                    Check(Math.Abs(page.Top - canvas.Top) < 1 && ((PointF)Field(viewer, "pan")).X == 0, "PDF page not aligned to top center");
                    Set(viewer, "pan", new PointF(30, -40));
                }
                Call(viewer, "Prev");
                Pump(delegate { return (bool)Field(viewer, "loadFailed"); });
                Check((float)Field(viewer, "zoomFactor") == 1F && (PointF)Field(viewer, "pan") == PointF.Empty, "new file inherited PDF zoom or pan");
                Call(viewer, "Next");
                Check(viewer.CurrentPath == MakePdf(), "failed PDF trapped navigation");
                viewer.ClosePreview();
            }
        }
        private static void Routing()
        {
            MainForm form = (MainForm)FormatterServices.GetUninitializedObject(typeof(MainForm));
            AppInfo script = new AppInfo { TargetPath = @"C:\not-real\script.ps1", IsFile = true };
            Set(form, "contentMode", SidebarControl.ContentMode.Software);
            Check(!(bool)Call(form, "IsEmbeddedViewerItem", script), "software script captured");
            AppInfo archive = new AppInfo { TargetPath = @"C:\not-real\pack.tar.gz", IsFile = true };
            Check(!(bool)Call(form, "IsEmbeddedViewerItem", archive), "software archive captured");
            Set(form, "contentMode", SidebarControl.ContentMode.Website);
            Check((bool)Call(form, "IsEmbeddedViewerItem", script), "resource script not previewed");
            Check((bool)Call(form, "IsEmbeddedViewerItem", archive), "resource archive not previewed");
            foreach (string url in new string[] { "https://example.test/picture.png", "https://example.test/file.pdf", "https://example.test/file.txt" })
                Check(!(bool)Call(form, "IsEmbeddedViewerItem", new AppInfo { TargetPath = url, IsFile = true }), "URL captured: " + url);
            Check(MediaRules.MatchCategoryExt("证件", "note.txt") && MediaRules.MatchCategoryExt("证件", "scan.pdf")
                && MediaRules.MatchCategoryExt("证件", "note.docx") && !MediaRules.MatchCategoryExt("证件", "movie.mp4"), "credential formats");
            AppInfo mp4 = new AppInfo { TargetPath = @"C:\not-real\clip.mp4", IsFile = true };
            AppInfo phone = new AppInfo { TargetPath = @"C:\not-real\phone.3gp", IsFile = true };
            AppInfo rmvb = new AppInfo { TargetPath = @"C:\not-real\old.rmvb", IsFile = true };
            Check((bool)Call(form, "IsEmbeddedViewerItem", phone), "3gp not previewed internally");
            Check(!(bool)Call(form, "IsEmbeddedViewerItem", rmvb), "rmvb captured by internal viewer");
            Set(form, "shownApps", new List<AppInfo> { mp4, phone, rmvb });
            List<string> videos = (List<string>)Call(form, "MediaSequence", (Func<string, bool>)MediaRules.IsVideo, false);
            Check(videos.Count == 2 && videos[0] == mp4.TargetPath && videos[1] == phone.TargetPath,
                "mixed video sequence: " + string.Join(",", videos.ToArray()));
            Set(form, "shownApps", new List<AppInfo> { new AppInfo { TargetPath = @"\\offline-test\share\missing.png", IsFile = true } });
            List<string> sequence = (List<string>)Call(form, "MediaSequence", (Func<string, bool>)MediaRules.IsImageDocument, false);
            Check(sequence.Count == 1, "background existence checks");
            // The uninitialized form is only used for methods that inspect these fields; never show/dispose it.
            GC.SuppressFinalize(form);
        }

        // ===== 压缩包 =====

        private static readonly string[][] ArchiveSample =
        {
            new string[] { "说明 文件.txt", "hello" },
            new string[] { "子目录 a/图片.png", new string('x', 5000) },
            new string[] { "子目录 a/深层/e.md", "# t" },
            new string[] { "空目录/", null },
            new string[] { "./点开头.txt", "1" },
            new string[] { "a\\b.txt", "22" },
            new string[] { "file10.txt", "0123456789" },
            new string[] { "file2.txt", "01" },
        };

        /// <summary>names 为 null 时由 ZipArchive 自行决定（非 ASCII 名设置 UTF-8 标记）。</summary>
        private static string MakeZip(string name, Encoding names, string[][] entries)
        {
            string path = Path.Combine(root, name);
            if (File.Exists(path)) File.Delete(path);
            using (FileStream stream = new FileStream(path, FileMode.CreateNew))
            using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create, false, names))
                foreach (string[] e in entries)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(e[0]);
                    entry.LastWriteTime = new DateTimeOffset(2024, 5, 6, 7, 8, 0, TimeSpan.Zero);
                    if (e[1] != null)
                        using (Stream body = entry.Open()) { byte[] data = Encoding.UTF8.GetBytes(e[1]); body.Write(data, 0, data.Length); }
                }
            return path;
        }

        private static ArchiveEntryInfo Find(ArchivePreview preview, string path)
        {
            ArchiveEntryInfo node = preview.Root;
            foreach (string part in path.Split('/'))
            {
                string name = part;
                node = node.Children == null ? null : node.Children.Find(delegate(ArchiveEntryInfo c) { return c.Name == name; });
                if (node == null) return null;
            }
            return node;
        }

        private static void ArchiveZip()
        {
            List<Encoding> encodings = new List<Encoding> { null, new UTF8Encoding(false) };
            if (Encoding.Default.CodePage == 936) encodings.Add(Encoding.Default);
            foreach (Encoding names in encodings)
            {
                string label = names == null ? "flagged UTF-8" : names is UTF8Encoding ? "unflagged UTF-8" : "GBK";
                string path = MakeZip("names.zip", names, ArchiveSample);
                // 测试前提：后两种文件名确实没有 UTF-8 标记（通用标志位 bit 11）
                byte[] head = File.ReadAllBytes(path);
                Check(((head[7] & 0x08) != 0) == (names == null), label + ": unexpected UTF-8 flag");
                ArchivePreview p = ArchivePreview.Read(path, CancellationToken.None);
                Check(p.FileCount == 7 && p.FolderCount == 4, label + ": counts " + p.FileCount + "/" + p.FolderCount);
                Check(p.TotalSize == 5 + 5000 + 3 + 1 + 2 + 10 + 2 && !p.SizeUnknown, label + ": total " + p.TotalSize);
                Check(p.ArchiveBytes == new FileInfo(path).Length, label + ": archive bytes");
                ArchiveEntryInfo sub = Find(p, "子目录 a");
                Check(sub != null && sub.IsFolder && sub.Size == 5003 && sub.FileCount == 2 && sub.FolderCount == 1, label + ": folder aggregate");
                ArchiveEntryInfo md = Find(p, "子目录 a/深层/e.md");
                // zip 记录的是本地时钟时间（DOS 时间，无时区）
                Check(md != null && md.Size == 3 && md.Modified == new DateTime(2024, 5, 6, 7, 8, 0),
                    label + ": nested file " + (md == null ? "missing" : md.Size + " " + md.Modified.ToString("o")));
                Check(Find(p, "说明 文件.txt") != null && Find(p, "点开头.txt") != null && Find(p, "a/b.txt") != null, label + ": names / normalization");
                Check(Find(p, "空目录") != null && Find(p, "空目录").IsFolder && Find(p, "空目录").Children.Count == 0, label + ": explicit empty folder");
                Check(p.Root.Children.TrueForAll(delegate(ArchiveEntryInfo c) { return c.Name.Length > 0 && c.Name != "."; }), label + ": empty segment node");
            }
        }

        private static void ArchiveEncryption()
        {
            string path = MakeZip("mixed.zip", null, new[] { new[] { "first.txt", "a" }, new[] { "plain.txt", "b" },
                new[] { "first.txt", "cc" }, new[] { "锁定.verylongformat", "d" } });
            // 只改目录和本地头的加密位，预览不读取文件内容。重复条目以后出现的为准。
            byte[] data = File.ReadAllBytes(path);
            int offset = BitConverter.ToInt32(data, data.Length - 6);
            for (int i = 0; i < 4; i++)
            {
                if (i == 0 || i == 3)
                {
                    data[offset + 8] |= 1;
                    data[BitConverter.ToInt32(data, offset + 42) + 6] |= 1;
                }
                offset += 46 + BitConverter.ToUInt16(data, offset + 28) + BitConverter.ToUInt16(data, offset + 30) + BitConverter.ToUInt16(data, offset + 32);
            }
            File.WriteAllBytes(path, data);
            ArchivePreview p = ArchivePreview.Read(path, CancellationToken.None);
            Check(p.HasEncrypted && Find(p, "锁定.verylongformat").Encrypted && !Find(p, "plain.txt").Encrypted
                && !Find(p, "first.txt").Encrypted && p.TotalSize == 4, "mixed ZIP flags or duplicate update lost");
            using (ArchiveViewerControl viewer = new ArchiveViewerControl())
            {
                viewer.Open(new List<string> { path }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                ListView list = (ListView)Field(viewer, "list");
                int locked = ((List<ArchiveEntryInfo>)Field(viewer, "rows")).FindIndex(entry => entry.Encrypted);
                Check(locked >= 0 && list.Items[locked].SubItems[2].Text.StartsWith("已加密"), "encrypted state hidden after the type");
            }
        }

        private static void ArchiveEntryLimit()
        {
            foreach (int count in new[] { (int)ushort.MaxValue, ArchivePreview.MaxEntries, ArchivePreview.MaxEntries + 1 })
            {
                string path = Path.Combine(root, "entries-" + count + ".zip");
                using (FileStream stream = File.Create(path))
                using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create))
                    for (int i = 0; i < count; i++) zip.CreateEntry("f" + i);
                if (count == ushort.MaxValue)
                {
                    // 某些写入器在恰好 65535 项时也写 ZIP64，去掉这两条扩展记录构造合法 ZIP32。
                    byte[] data = File.ReadAllBytes(path);
                    int locator = data.Length - 22 - 20;
                    if (BitConverter.ToUInt32(data, locator) == 0x07064b50)
                    {
                        int record = checked((int)BitConverter.ToInt64(data, locator + 8));
                        Array.Copy(data, locator + 20, data, record, 22);
                        BitConverter.GetBytes((uint)BitConverter.ToInt64(data, record + 40)).CopyTo(data, record + 12);
                        BitConverter.GetBytes((uint)BitConverter.ToInt64(data, record + 48)).CopyTo(data, record + 16);
                        Array.Resize(ref data, record + 22);
                        File.WriteAllBytes(path, data);
                    }
                }
                MethodInfo direct = typeof(ArchivePreview).GetMethod("ReadZip", BindingFlags.NonPublic | BindingFlags.Static);
                Check(direct.Invoke(null, new object[] { path, CancellationToken.None }) != null, "unexpected native ZIP fallback: " + count);
                ArchivePreview p = ArchivePreview.Read(path, CancellationToken.None);
                Check(p.FileCount == Math.Min(count, ArchivePreview.MaxEntries) && p.Truncated == (count > ArchivePreview.MaxEntries)
                    && (p.Truncated ? p.Warning.Contains("条目") : p.Warning == null), "real ZIP64 entry boundary: " + count);
                Expect<OperationCanceledException>(delegate { ArchivePreview.Read(path, new CancellationToken(true)); });
            }
        }

        private static string SystemTar()
        {
            string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            return File.Exists(tar) && File.Exists(Path.Combine(Environment.SystemDirectory, "archiveint.dll")) ? tar : null;
        }

        /// <summary>4-9：EOCD 预读条目数（含 ZIP64 与注释里的假签名）；声明超限的 zip 改走流式；耗时预算截断。</summary>
        private static void ArchiveLimits()
        {
            MethodInfo declared = typeof(ArchivePreview).GetMethod("ZipDeclaredEntries", BindingFlags.NonPublic | BindingFlags.Static);
            Func<string, long> declaredEntries = delegate(string p)
            {
                using (FileStream stream = File.OpenRead(p)) return (long)declared.Invoke(null, new object[] { stream, null, null });
            };

            // 普通 zip 读到真实条目数；空 zip 为 0
            string path = MakeZip("limits.zip", null, ArchiveSample);
            Check(declaredEntries(path) == 8, "declared entries of sample zip");
            string empty = Path.Combine(root, "empty.zip");
            if (File.Exists(empty)) File.Delete(empty);
            using (FileStream s = new FileStream(empty, FileMode.CreateNew))
            using (ZipArchive zip = new ZipArchive(s, ZipArchiveMode.Create)) { }
            Check(declaredEntries(empty) == 0, "declared entries of empty zip");

            // 注释里藏一个假 EOCD（声称 999 条）：预读必须仍按真实记录返回
            byte[] eocd = File.ReadAllBytes(empty);   // 22 字节、无注释
            List<byte> crafted = new List<byte>();
            byte[] realEocd = (byte[])eocd.Clone();
            realEocd[20] = 30;   // 注释长度 30
            crafted.AddRange(realEocd);
            byte[] fakeEocd = new byte[22];
            fakeEocd[0] = 0x50; fakeEocd[1] = 0x4B; fakeEocd[2] = 0x05; fakeEocd[3] = 0x06;
            fakeEocd[10] = 0xE7; fakeEocd[11] = 0x03;   // 999 条
            crafted.AddRange(fakeEocd);
            crafted.AddRange(new byte[8]);
            string commented = Path.Combine(root, "commented.zip");
            File.WriteAllBytes(commented, crafted.ToArray());
            Check(declaredEntries(commented) == 0, "fake EOCD in comment must not win");

            // ZIP64：EOCD 条目数 0xFFFF，真实条目数在 ZIP64 EOCD 记录里
            byte[] record = new byte[56];
            record[0] = 0x50; record[1] = 0x4B; record[2] = 0x06; record[3] = 0x06;
            BitConverter.GetBytes((long)44).CopyTo(record, 4);        // 记录剩余长度
            BitConverter.GetBytes((long)300000).CopyTo(record, 24);   // 本盘条目数
            BitConverter.GetBytes((long)300000).CopyTo(record, 32);   // 条目总数
            byte[] locator = new byte[20];
            locator[0] = 0x50; locator[1] = 0x4B; locator[2] = 0x06; locator[3] = 0x07;
            BitConverter.GetBytes((long)0).CopyTo(locator, 8);        // ZIP64 EOCD 在文件开头
            BitConverter.GetBytes(1).CopyTo(locator, 16);             // 总磁盘数 1
            byte[] zip64Eocd = (byte[])eocd.Clone();
            zip64Eocd[8] = 0xFF; zip64Eocd[9] = 0xFF; zip64Eocd[10] = 0xFF; zip64Eocd[11] = 0xFF;
            crafted.Clear();
            crafted.AddRange(record); crafted.AddRange(locator); crafted.AddRange(zip64Eocd);
            string zip64 = Path.Combine(root, "zip64.zip");
            File.WriteAllBytes(zip64, crafted.ToArray());
            Check(declaredEntries(zip64) == 300000, "ZIP64 declared entries");
            // 强制 ZIP64 的小包仍可在普通 EOCD 里保留计数和偏移，而非哨兵值。
            byte[] sample = File.ReadAllBytes(path);
            int end = sample.Length - 22;
            BitConverter.GetBytes(8L).CopyTo(record, 24); BitConverter.GetBytes(8L).CopyTo(record, 32);
            BitConverter.GetBytes((long)BitConverter.ToUInt32(sample, end + 12)).CopyTo(record, 40);
            BitConverter.GetBytes((long)BitConverter.ToUInt32(sample, end + 16)).CopyTo(record, 48);
            BitConverter.GetBytes((long)end).CopyTo(locator, 8);
            crafted = new List<byte>(sample);
            crafted.InsertRange(end, Concat(record, locator));
            string forced = Path.Combine(root, "forced.zip");
            File.WriteAllBytes(forced, crafted.ToArray());
            Check(declaredEntries(forced) == 8 && ArchivePreview.Read(forced, CancellationToken.None).FileCount == 7, "small forced ZIP64");

            // 声明条目数超限：改走 libarchive 流式读取，真实条目照常列出
            if (SystemTar() == null) { Console.WriteLine("  skipped: system libarchive missing, streaming fallback untested"); }
            else
            {
                byte[] big = File.ReadAllBytes(path);   // limits.zip，无注释
                int eocdAt = big.Length - 22;
                Check(BitConverter.ToUInt32(big, eocdAt) == 0x06054b50u, "sample zip EOCD located");
                byte[] record2 = new byte[56];
                record2[0] = 0x50; record2[1] = 0x4B; record2[2] = 0x06; record2[3] = 0x06;
                BitConverter.GetBytes((long)44).CopyTo(record2, 4);
                BitConverter.GetBytes((long)300000).CopyTo(record2, 24);
                BitConverter.GetBytes((long)300000).CopyTo(record2, 32);
                BitConverter.GetBytes((long)BitConverter.ToUInt32(big, eocdAt + 12)).CopyTo(record2, 40);   // 中央目录大小
                BitConverter.GetBytes((long)BitConverter.ToUInt32(big, eocdAt + 16)).CopyTo(record2, 48);   // 中央目录偏移
                byte[] locator2 = new byte[20];
                locator2[0] = 0x50; locator2[1] = 0x4B; locator2[2] = 0x06; locator2[3] = 0x07;
                BitConverter.GetBytes((long)eocdAt).CopyTo(locator2, 8);
                BitConverter.GetBytes(1).CopyTo(locator2, 16);
                big[eocdAt + 8] = 0xFF; big[eocdAt + 9] = 0xFF; big[eocdAt + 10] = 0xFF; big[eocdAt + 11] = 0xFF;
                byte[] head = new byte[eocdAt];
                Array.Copy(big, head, eocdAt);
                List<byte> huge = new List<byte>();
                huge.AddRange(head); huge.AddRange(record2); huge.AddRange(locator2);
                huge.AddRange(new List<byte>(big).GetRange(eocdAt, big.Length - eocdAt));
                string hugePath = Path.Combine(root, "huge.zip");
                File.WriteAllBytes(hugePath, huge.ToArray());
                ArchivePreview p = ArchivePreview.Read(hugePath, CancellationToken.None);
                Check(p.FileCount == 7 && p.FolderCount == 4, "huge declared zip streams real entries: " + p.FileCount + "/" + p.FolderCount);
            }

            // 耗时预算：预算耗尽后截断并说明
            TimeSpan oldBudget = ArchivePreview.ReadBudget;
            ArchivePreview.ReadBudget = TimeSpan.FromTicks(-1);
            try
            {
                ArchivePreview p = ArchivePreview.Read(path, CancellationToken.None);
                Check(p.Truncated && p.Warning != null && p.Warning.IndexOf("耗时") >= 0, "budget truncates with warning");
                if (SystemTar() != null)
                {
                    string tar = MakeTar("budget.tar", new List<byte[]> { Encoding.ASCII.GetBytes("ok.txt") }, null);
                    p = ArchivePreview.Read(tar, CancellationToken.None);
                    Check(p.Truncated && p.Warning.Contains("耗时"), "native open timeout misreported");
                }
            }
            finally { ArchivePreview.ReadBudget = oldBudget; }
        }

        private static void ArchiveFolderLimit()
        {
            string path = Path.Combine(root, "folders.zip");
            using (FileStream stream = File.Create(path))
            using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                for (int i = 0; i < ArchivePreview.MaxFolders - 1; i++) zip.CreateEntry(i + "/");
                zip.CreateEntry("0/kept.txt");
                zip.CreateEntry("extra/deep/missing.txt");
            }
            ArchivePreview p = ArchivePreview.Read(path, CancellationToken.None);
            Check(p.Truncated && p.FolderCount == ArchivePreview.MaxFolders - 1 && Find(p, "extra") == null,
                "folder limit left a partial path: " + p.FolderCount);
            Check(p.Warning.Contains("文件夹") && Find(p, "0/kept.txt") != null, "missing folder warning or lost earlier file");
        }

        private static void RunTar(string tar, string arguments)
        {
            ProcessStartInfo info = new ProcessStartInfo(tar, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (Process process = Process.Start(info))
            {
                string error = process.StandardError.ReadToEnd();
                Check(process.WaitForExit(60000) && process.ExitCode == 0, "tar " + arguments + " failed: " + error);
            }
        }

        private static void ArchiveLibArchive()
        {
            string tar = SystemTar();
            if (tar == null) { Console.WriteLine("  skipped: system libarchive (tar.exe / archiveint.dll) not present"); return; }
            string src = Path.Combine(root, "arc-src");
            Directory.CreateDirectory(Path.Combine(src, "子目录 a", "深层"));
            File.WriteAllText(Path.Combine(src, "说明 文件.txt"), "hello");
            File.WriteAllText(Path.Combine(src, "子目录 a", "图片.png"), new string('x', 5000));
            File.WriteAllText(Path.Combine(src, "子目录 a", "深层", "e.md"), "# t");
            File.WriteAllText(Path.Combine(src, "数据 2024.csv"), "a,b");
            string[][] formats =
            {
                new string[] { "t.tar.gz", "-czf" }, new string[] { "t.tar.xz", "-cJf" }, new string[] { "t.tar.bz2", "-cjf" },
                new string[] { "t.tar.zst", "--zstd -cf" }, new string[] { "t.7z", "--format 7zip -cf" }, new string[] { "t.tar", "-cf" },
            };
            foreach (string[] format in formats)
            {
                string path = Path.Combine(root, format[0]);
                RunTar(tar, format[1] + " \"" + path + "\" -C \"" + src + "\" .");
                ArchivePreview p = ArchivePreview.Read(path, CancellationToken.None);
                Check(p.FileCount == 4 && p.FolderCount == 2, format[0] + ": counts " + p.FileCount + "/" + p.FolderCount);
                Check(Find(p, "数据 2024.csv") != null && Find(p, "说明 文件.txt") != null, format[0] + ": unicode names");
                ArchiveEntryInfo png = Find(p, "子目录 a/图片.png");
                Check(png != null && png.Size == 5000 && png.Modified != DateTime.MinValue, format[0] + ": nested entry");
                Check(p.TotalSize == 5 + 5000 + 3 + 3 && p.Warning == null && !p.Truncated, format[0] + ": totals");
            }

            // ZipArchive 读不了的 zip 走 libarchive：emoji（增补平面）名与 GBK 名都要正确
            // （系统 tar.exe 打包含 emoji 的文件名会崩溃，这里用 .NET 生成 zip 后直接调用 libarchive 路径）
            MethodInfo viaLibArchive = typeof(ArchivePreview).GetNestedType("LibArchive", BindingFlags.NonPublic)
                .GetMethod("Read", BindingFlags.Public | BindingFlags.Static);
            string[][] emojiSample = { new string[] { "😀 表情.txt", "emoji" }, new string[] { "目录/说明.txt", "x" } };
            List<Encoding> zipNames = new List<Encoding> { null };
            if (Encoding.Default.CodePage == 936) zipNames.Add(Encoding.Default);
            foreach (Encoding names in zipNames)
            {
                string[][] sample = names == null ? emojiSample : new string[][] { emojiSample[1], new string[] { "中文 名.txt", "y" } };
                string path = MakeZip("libarchive.zip", names, sample);
                ArchivePreview p = (ArchivePreview)viaLibArchive.Invoke(null, new object[] { path, CancellationToken.None });
                foreach (string[] e in sample)
                    Check(Find(p, e[0]) != null, (names == null ? "UTF-8" : "GBK") + " zip via libarchive lost name: " + e[0]);
            }

            // 单文件压缩流：列出去掉 .gz 后的文件名，大小未知
            string gz = Path.Combine(root, "log.txt.gz");
            using (FileStream stream = File.Create(gz))
            using (GZipStream zip = new GZipStream(stream, CompressionMode.Compress))
            { byte[] data = Encoding.UTF8.GetBytes("hello world"); zip.Write(data, 0, data.Length); }
            ArchivePreview raw = ArchivePreview.Read(gz, CancellationToken.None);
            Check(raw.FileCount == 1 && raw.Root.Children[0].Name == "log.txt" && raw.Root.Children[0].Size == -1 && raw.SizeUnknown, "raw gz");

            // 扩展名是压缩包、内容不是：raw 兜底不能把任意文件当成单文件压缩流
            string fake = WriteText("fake.gz", "not a gzip stream", Encoding.ASCII);
            Expect<InvalidDataException>(delegate { ArchivePreview.Read(fake, CancellationToken.None); });
            string junk = Path.Combine(root, "junk.rar");
            byte[] noise = new byte[4096]; new Random(7).NextBytes(noise); File.WriteAllBytes(junk, noise);
            try { ArchivePreview.Read(junk, CancellationToken.None); throw new Exception("junk rar accepted"); }
            catch (InvalidDataException ex) { Check(ex.Message == "无法识别的压缩包格式", "junk message: " + ex.Message); }
            // mtree 清单伪装成 .tar：不能被当成压缩包解析（mtree 读取器会按 contents= 访问外部/网络路径）
            string mtreeTarget = WriteText("mtree-target.txt", "x", Encoding.ASCII);
            string mtree = WriteText("mtree.tar", "#mtree\n./probe.txt type=file size=1 contents=" + mtreeTarget.Replace('\\', '/') + "\n", Encoding.ASCII);
            Expect<InvalidDataException>(delegate { ArchivePreview.Read(mtree, CancellationToken.None); });
            // 0 字节的 .zip：libarchive 视为空归档，查看器显示「压缩包为空」
            string emptyZip = WriteText("empty.zip", "", Encoding.ASCII);
            ArchivePreview empty = ArchivePreview.Read(emptyZip, CancellationToken.None);
            Check(empty.FileCount == 0 && empty.Root.Children.Count == 0, "empty zip");

            // 下载不完整的 tar.gz：列出已读到的部分并给出提示
            string many = Path.Combine(root, "arc-many");
            Directory.CreateDirectory(many);
            Random random = new Random(11);
            for (int i = 0; i < 20; i++) { byte[] data = new byte[20000]; random.NextBytes(data); File.WriteAllBytes(Path.Combine(many, "f" + i + ".bin"), data); }
            string full = Path.Combine(root, "many.tar.gz");
            RunTar(tar, "-czf \"" + full + "\" -C \"" + many + "\" .");
            byte[] bytes = File.ReadAllBytes(full);
            string cut = Path.Combine(root, "cut.tar.gz");
            byte[] half = new byte[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, half, 0, half.Length);
            File.WriteAllBytes(cut, half);
            ArchivePreview partial = ArchivePreview.Read(cut, CancellationToken.None);
            Check(partial.Warning != null && partial.FileCount > 0 && partial.FileCount < 20, "truncated: " + partial.FileCount + " " + partial.Warning);
        }

        private static void ArchiveSharing()
        {
            string zip = MakeZip("shared.zip", null, ArchiveSample);
            List<string> targets = new List<string> { zip };
            string tar = SystemTar();
            if (tar != null)
            {
                string src = Path.Combine(root, "arc-share");
                Directory.CreateDirectory(src);
                File.WriteAllText(Path.Combine(src, "a.txt"), "a");
                string tgz = Path.Combine(root, "shared.tar.gz");
                RunTar(tar, "-czf \"" + tgz + "\" -C \"" + src + "\" .");
                targets.Add(tgz);
            }
            foreach (string path in targets)
            {
                // 其他程序正以读写方式打开文件时仍能列出内容
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                    Check(ArchivePreview.Read(path, CancellationToken.None).FileCount > 0, "shared read: " + path);
                Expect<OperationCanceledException>(delegate { ArchivePreview.Read(path, new CancellationToken(true)); });
                ArchivePreview.Read(path, CancellationToken.None);
                string moved = path + ".moved";
                File.Move(path, moved); File.Delete(moved);   // 读取结束后不残留句柄
            }
        }

        private static void ArchiveViewer()
        {
            using (Form form = new Form())
            using (ArchiveViewerControl viewer = new ArchiveViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(900, 600);
                IntPtr handle = form.Handle; handle = viewer.Handle;
                string first = MakeZip("view1.zip", null, ArchiveSample);
                string second = MakeZip("view2.zip", null, new string[][] { new string[] { "only.txt", "x" } });
                string broken = WriteText("broken.zip", "PK not really", Encoding.ASCII);
                for (int i = 0; i < 30; i++) { viewer.Open(new List<string> { first, second }, i % 2); viewer.ClosePreview(); }
                viewer.Open(new List<string> { first, second }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check(Field(viewer, "current") != null, "zip not loaded: " + Field(viewer, "failureText"));
                List<ArchiveEntryInfo> rows = (List<ArchiveEntryInfo>)Field(viewer, "rows");
                ListView list = (ListView)Field(viewer, "list");
                // 窗体未显示时子控件不建句柄；虚拟列表的选中状态依赖句柄
                handle = list.Handle;
                Check(rows.Count == 7 && rows[0] != null && list.VirtualListSize == rows.Count && Shown(list), "root rows " + rows.Count);
                int lastFolder = rows.FindLastIndex(delegate(ArchiveEntryInfo r) { return r.IsFolder; });
                int firstFile = rows.FindIndex(delegate(ArchiveEntryInfo r) { return !r.IsFolder; });
                Check(lastFolder < firstFile, "folders not first");
                Check(rows.FindIndex(delegate(ArchiveEntryInfo r) { return r.Name == "file2.txt"; })
                    < rows.FindIndex(delegate(ArchiveEntryInfo r) { return r.Name == "file10.txt"; }), "natural order");
                Check(((string)Call(viewer, "Summary")).Contains("7 个文件"), "summary: " + Call(viewer, "Summary"));
                for (int i = 0; i < rows.Count; i++) list.Items[i].ToString();   // 每一行都能生成列表项

                ArchiveEntryInfo sub = rows.Find(delegate(ArchiveEntryInfo r) { return r.Name == "子目录 a"; });
                Call(viewer, "ShowFolder", sub, null);
                Check(rows.Count == 3 && rows[0] == null && rows[1].Name == "深层" && rows[2].Name == "图片.png", "sub rows");
                Check(list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 1, "entering a folder should select its first entry, not the up row");
                list.SelectedIndices.Clear(); list.SelectedIndices.Add(0);
                Call(viewer, "SortBy", 1);
                Check(list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 0 && rows[0] == null, "up row selection lost by sort");
                Call(viewer, "SortBy", 1);
                Check(rows[0] == null && rows[1].IsFolder && !rows[2].IsFolder && list.SelectedIndices[0] == 0, "reversing mixed rows moved the up row or folder");
                Call(viewer, "SortBy", 1);
                Check(HeaderFormat(list, 1) == 0x0200 && HeaderFormat(list, 0) == 0, "sort arrow: name=" + HeaderFormat(list, 0) + " size=" + HeaderFormat(list, 1));
                Call(viewer, "SortBy", 0);
                Check(HeaderFormat(list, 0) == 0x0400 && HeaderFormat(list, 1) == 0, "sort arrow reset");
                System.Collections.IList crumbs = (System.Collections.IList)Field(viewer, "crumbs");
                FieldInfo target = crumbs.Count > 0 ? crumbs[0].GetType().GetField("Target") : null;
                Check(crumbs.Count == 2 && target.GetValue(crumbs[0]) != null && target.GetValue(crumbs[1]) == null, "crumbs " + crumbs.Count);
                Call(viewer, "GoUp");
                Check(Field(viewer, "folder") == Field(viewer, "current").GetType().GetField("Root").GetValue(Field(viewer, "current"))
                    && list.SelectedIndices.Count == 1 && rows[list.SelectedIndices[0]] == sub, "up did not reselect origin folder");

                Call(viewer, "SortBy", 1);   // 大小：默认从大到小，文件夹仍在前
                List<ArchiveEntryInfo> files = rows.FindAll(delegate(ArchiveEntryInfo r) { return !r.IsFolder; });
                for (int i = 1; i < files.Count; i++) Check(files[i - 1].Size >= files[i].Size, "size order");
                Check(rows.FindLastIndex(delegate(ArchiveEntryInfo r) { return r.IsFolder; }) < rows.FindIndex(delegate(ArchiveEntryInfo r) { return !r.IsFolder; }), "folders first after sort");
                Call(viewer, "SortBy", 0);
                Check(rows.FindIndex(delegate(ArchiveEntryInfo r) { return r.Name == "file2.txt"; })
                    < rows.FindIndex(delegate(ArchiveEntryInfo r) { return r.Name == "file10.txt"; }), "name order restored");
                ArchiveEntryInfo[] original = rows.ToArray();
                Call(viewer, "SortBy", 0);
                Check(rows[0] == original[lastFolder] && rows[firstFile] == original[original.Length - 1]
                    && rows[list.SelectedIndices[0]] == sub, "name reverse lost grouping or selection");
                Call(viewer, "SortBy", 0);

                list.SelectedIndices.Clear(); list.SelectedIndices.Add(firstFile);
                Call(viewer, "ActivateSelected");
                Check(Field(viewer, "hint") != null && Field(viewer, "folder") != null, "file activation hint");

                Call(viewer, "Step", 1);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check((int)Field(viewer, "index") == 1 && rows.Count == 1 && rows[0].Name == "only.txt", "step to next archive");
                Check(Field(viewer, "hint") == null, "hint carried over to another archive");

                viewer.Open(new List<string> { broken }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check((bool)Field(viewer, "loadFailed") && !string.IsNullOrEmpty((string)Field(viewer, "failureText")) && !Shown(list), "broken zip");
                viewer.ClosePreview();
                Check(rows.Count == 0 && list.VirtualListSize == 0 && !Shown(viewer), "closed viewer retained rows");
            }
            Application.DoEvents();
        }

        // ===== 手工构造 tar（GNU 风格原始字节名称、pax 超长路径）=====

        private static void Octal(byte[] header, int offset, int length, long value)
        {
            Encoding.ASCII.GetBytes(Convert.ToString(value, 8).PadLeft(length - 1, '0')).CopyTo(header, offset);
            header[offset + length - 1] = 0;
        }

        private static byte[] TarHeader(byte[] name, long size, char type)
        {
            byte[] h = new byte[512];
            Array.Copy(name, h, Math.Min(100, name.Length));
            Octal(h, 100, 8, 420); Octal(h, 108, 8, 0); Octal(h, 116, 8, 0);
            Octal(h, 124, 12, size); Octal(h, 136, 12, 1700000000);
            h[156] = (byte)type;
            Encoding.ASCII.GetBytes("ustar").CopyTo(h, 257); h[263] = (byte)'0'; h[264] = (byte)'0';
            for (int i = 148; i < 156; i++) h[i] = 32;
            int sum = 0; foreach (byte b in h) sum += b;
            Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0')).CopyTo(h, 148); h[154] = 0; h[155] = 32;
            return h;
        }

        private static void TarBlock(Stream output, byte[] header, byte[] data)
        {
            output.Write(header, 0, 512);
            output.Write(data, 0, data.Length);
            if (data.Length % 512 != 0) output.Write(new byte[512 - data.Length % 512], 0, 512 - data.Length % 512);
        }

        /// <summary>names 为原始字节（不经 pax 转码，同 GNU tar 默认格式）；paxPath 非空时追加一个用 pax 记录写长路径的文件。</summary>
        private static string MakeTar(string fileName, List<byte[]> names, string paxPath)
        {
            string path = Path.Combine(root, fileName);
            using (FileStream output = File.Create(path))
            {
                foreach (byte[] name in names) TarBlock(output, TarHeader(name, 1, '0'), new byte[] { 65 });
                if (paxPath != null)
                {
                    byte[] value = Encoding.UTF8.GetBytes(paxPath);
                    int body = 1 + "path=".Length + value.Length + 1;   // 空格 + 键= + 值 + 换行
                    int length = body + body.ToString().Length;
                    if (length.ToString().Length != body.ToString().Length) length++;
                    byte[] record = Concat(Concat(Encoding.ASCII.GetBytes(length + " path="), value), new byte[] { 10 });
                    TarBlock(output, TarHeader(Encoding.ASCII.GetBytes("PaxHeader/deep"), record.Length, 'x'), record);
                    TarBlock(output, TarHeader(Encoding.ASCII.GetBytes("deep-placeholder"), 1, '0'), new byte[] { 66 });
                }
                output.Write(new byte[1024], 0, 1024);
            }
            return path;
        }

        private static void ArchiveHostile()
        {
            if (SystemTar() == null) { Console.WriteLine("  skipped: system libarchive not present"); return; }
            // GNU 风格原始字节名称：UTF-8、GBK，以及 .NET Framework 路径函数会拒绝的字符
            string[] odd = { "utf8-中文.txt", "bad|name.txt", "quote\"x.md", "angle<>.log", "ctl\u0001.bin", "dir|x/inner.txt" };
            List<byte[]> names = new List<byte[]>();
            foreach (string name in odd) names.Add(Encoding.UTF8.GetBytes(name));
            if (Encoding.Default.CodePage == 936) names.Add(Encoding.Default.GetBytes("gbk-中文.txt"));
            string tar = MakeTar("odd.tar", names, null);
            ArchivePreview p = ArchivePreview.Read(tar, CancellationToken.None);
            foreach (string expected in odd)
                Check(Find(p, expected) != null, "raw tar name lost or garbled: " + expected);
            if (Encoding.Default.CodePage == 936) Check(Find(p, "gbk-中文.txt") != null, "GBK tar name garbled");
            using (Form form = new Form())
            using (ArchiveViewerControl viewer = new ArchiveViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(900, 600);
                IntPtr handle = form.Handle; handle = viewer.Handle;
                viewer.Open(new List<string> { tar }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check(Field(viewer, "current") != null, "odd names: " + Field(viewer, "failureText"));
                ListView list = (ListView)Field(viewer, "list");
                foreach (int column in new int[] { 2, 1, 3, 0 })
                {
                    Call(viewer, "SortBy", column);
                    for (int i = 0; i < list.VirtualListSize; i++) list.Items[i].ToString();   // 每一行都能生成（不因名称抛异常）
                }
                viewer.ClosePreview();
            }

            // zip 条目名含「|」：原样列出，不将包内名称作为本地路径处理
            string zip = MakeZip("pipe.zip", null, new string[][] { new string[] { "a#b.txt", "x" }, new string[] { "ok.txt", "y" } });
            byte[] bytes = File.ReadAllBytes(zip);
            for (int i = 0; i + 2 < bytes.Length; i++) if (bytes[i] == 'a' && bytes[i + 1] == '#' && bytes[i + 2] == 'b') bytes[i + 1] = (byte)'|';
            File.WriteAllBytes(zip, bytes);
            ArchivePreview pipe = ArchivePreview.Read(zip, CancellationToken.None);
            Check(Find(pipe, "a|b.txt") != null && Find(pipe, "ok.txt") != null, "zip with | in a name not listed");

            // 超深路径：30 万层的 pax 路径不能拖死读取，也不生成海量文件夹
            StringBuilder deep = new StringBuilder();
            for (int i = 0; i < 300000; i++) deep.Append("a/");
            deep.Append("x.txt");
            string deepTar = MakeTar("deep.tar", new List<byte[]> { Encoding.ASCII.GetBytes("ok.txt") }, deep.ToString());
            Stopwatch elapsed = Stopwatch.StartNew();
            ArchivePreview deepPreview = ArchivePreview.Read(deepTar, CancellationToken.None);
            Console.WriteLine("  300k-level path: " + elapsed.ElapsedMilliseconds + " ms");
            Check(elapsed.ElapsedMilliseconds < 5000 && Find(deepPreview, "ok.txt") != null && deepPreview.FolderCount == 0
                && deepPreview.Warning != null && deepPreview.Warning.Contains("层级过深"),
                "deep path handling: files=" + deepPreview.FileCount + " folders=" + deepPreview.FolderCount + " warning=" + deepPreview.Warning);
            StringBuilder within = new StringBuilder();
            for (int i = 0; i < ArchivePreview.MaxDepth - 1; i++) within.Append("d/");
            within.Append("leaf.txt");
            ArchivePreview withinPreview = ArchivePreview.Read(MakeTar("within.tar", new List<byte[]>(), within.ToString()), CancellationToken.None);
            Check(withinPreview.FolderCount == ArchivePreview.MaxDepth - 1 && withinPreview.Warning == null,
                "path within depth limit: folders=" + withinPreview.FolderCount + " warning=" + withinPreview.Warning);

            // lz4 魔数：libarchive 的 lz4 过滤器没有内置实现，注册后会去运行外部 lz4.exe
            string sandbox = Path.Combine(root, "lz4-sandbox");
            Directory.CreateDirectory(sandbox);
            File.Copy(Assembly.GetEntryAssembly().Location, Path.Combine(sandbox, "lz4.exe"));
            string evil = Path.Combine(sandbox, "evil.rar");
            File.WriteAllBytes(evil, new byte[] { 0x04, 0x22, 0x4D, 0x18, 0x64, 0x40, 0xA7, 0, 0, 0, 0, 0, 0, 0 });
            string previous = Environment.CurrentDirectory;
            Environment.CurrentDirectory = sandbox;
            try { Expect<InvalidDataException>(delegate { ArchivePreview.Read(evil, CancellationToken.None); }); }
            finally { Environment.CurrentDirectory = previous; }
            Thread.Sleep(500);
            Check(!File.Exists(Path.Combine(sandbox, "lz4-was-run.txt")), "an external decompressor program was started");

            // 损坏的 tar.gz（解压后不是 tar）：报告无法读取，而不是显示成一个名为 x.tar 的文件
            string broken = Path.Combine(root, "broken.tar.gz");
            using (FileStream stream = File.Create(broken))
            using (GZipStream gzip = new GZipStream(stream, CompressionMode.Compress))
            { byte[] noise = new byte[3000]; new Random(3).NextBytes(noise); gzip.Write(noise, 0, noise.Length); }
            Expect<InvalidDataException>(delegate { ArchivePreview.Read(broken, CancellationToken.None); });
        }

        private static void ArchiveGestures()
        {
            using (Form form = new Form())
            using (ArchiveViewerControl viewer = new ArchiveViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(900, 600);
                string path = MakeZip("gestures.zip", null, ArchiveSample);
                viewer.Open(new List<string> { path, path }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                int closes = 0;
                viewer.CloseRequested += delegate { closes++; };
                Func<Rectangle, MouseEventArgs> at = delegate(Rectangle r) { return new MouseEventArgs(MouseButtons.Left, 1, r.X + 5, r.Y + 5, 0); };
                MouseEventArgs back = at((Rectangle)Field(viewer, "backRect")), next = at((Rectangle)Field(viewer, "nextRect"));
                Call(viewer, "OnMouseDown", back); Call(viewer, "OnMouseUp", next);
                Check(closes == 0 && (int)Field(viewer, "index") == 0, "cross-button drag activated");
                Call(viewer, "OnMouseDown", next); viewer.Capture = false; Call(viewer, "OnMouseUp", next);
                Check((int)Field(viewer, "index") == 0, "capture loss activated navigation");
                ArchivePreview p = (ArchivePreview)Field(viewer, "current");
                ArchiveEntryInfo folder = Find(p, "子目录 a");
                Call(viewer, "ShowFolder", folder, null);
                object first = ((System.Collections.IList)Field(viewer, "crumbs"))[0];
                MouseEventArgs crumb = at((Rectangle)first.GetType().GetField("Bounds").GetValue(first));
                Call(viewer, "OnMouseDown", crumb); Call(viewer, "OnMouseUp", back);
                Check(Field(viewer, "folder") == folder, "breadcrumb drag activated");
                Call(viewer, "OnMouseDown", crumb); Call(viewer, "OnMouseUp", crumb);
                Check(Field(viewer, "folder") == p.Root, "breadcrumb click ignored");
                Call(viewer, "OnMouseDown", next); Call(viewer, "OnMouseUp", next);
                Check((int)Field(viewer, "index") == 1, "next click ignored");
                // 在读取完成前按下，完成后仍在同一按钮上松开，应当只切一次。
                Call(viewer, "OnMouseDown", next);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Call(viewer, "OnMouseUp", next);
                Check((int)Field(viewer, "index") == 0, "load completion cancelled a pending click");
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Call(viewer, "OnMouseDown", next); Call(viewer, "Step", 1); Call(viewer, "OnMouseUp", next);
                Check((int)Field(viewer, "index") == 1, "stale click survived a separate archive switch");
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Call(viewer, "OnMouseDown", back); Call(viewer, "OnMouseUp", back);
                Check(closes == 1 && !viewer.Capture, "back click or capture release");
            }
        }

        private static void ArchiveLayout()
        {
            using (DpiAwareForm form = new DpiAwareForm())
            using (ArchiveViewerControl viewer = new ArchiveViewerControl())
            {
                form.Controls.Add(viewer);
                viewer.Open(new List<string> { MakeZip("layout.zip", null, ArchiveSample) }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                ArchivePreview p = (ArchivePreview)Field(viewer, "current");
                Call(viewer, "ShowFolder", Find(p, "子目录 a/深层"), null);
                ListView list = (ListView)Field(viewer, "list");
                foreach (int dpi in new[] { 96, 144, 192, 96 })
                {
                    SetTestDpi(form, dpi, new Rectangle(10, 10, 960, 560));
                    viewer.Size = new Size(DpiHelper.Scale(240, dpi), DpiHelper.Scale(420, dpi));
                    Rectangle open = ((Control)Field(viewer, "externalButton")).Bounds;
                    foreach (object crumb in (System.Collections.IList)Field(viewer, "crumbs"))
                        Check(!open.IntersectsWith((Rectangle)crumb.GetType().GetField("Bounds").GetValue(crumb)), "breadcrumb overlapped external button");
                    viewer.Size = new Size(DpiHelper.Scale(480, dpi), DpiHelper.Scale(420, dpi));
                    Rectangle back = (Rectangle)Field(viewer, "backRect");
                    Check(back.Top == DpiHelper.Scale(6, dpi) && ((ImageList)Field(viewer, "icons")).ImageSize.Width == DpiHelper.Scale(16, dpi)
                        && ((ImageList)Field(viewer, "rowSpacer")).ImageSize.Height == DpiHelper.Scale(30, dpi), "archive DPI " + dpi);
                    int width = 0;
                    foreach (ColumnHeader column in list.Columns) width += column.Width;
                    Check(width <= list.ClientSize.Width && list.Columns[0].Width >= DpiHelper.Scale(100, dpi), "columns overflow at " + dpi);
                }
                p.Truncated = true; p.HasEncrypted = true;
                p.Warning = "文件夹超过 50,000 个，仅显示已读取的内容；部分条目路径层级过深，未列出";
                IntPtr listHandle = list.Handle;
                list.SelectedIndices.Clear(); list.SelectedIndices.Add(1);
                Call(viewer, "ActivateSelected");
                Check((string)Field(viewer, "hint") != null, "no file hint");
                int fullHint = 0;
                foreach (int width in new[] { 1000, 584, 480 })
                {
                    viewer.Width = width;
                    using (Bitmap frame = new Bitmap(viewer.Width, viewer.Height))
                    using (Graphics g = Graphics.FromImage(frame))
                    {
                        g.Clear(Theme.Background);
                        Call(viewer, "DrawInfoBar", g);
                        Rectangle bar = (Rectangle)Field(viewer, "infoBarRect");
                        Check(frame.GetPixel(20, bar.Top + bar.Height / 2).ToArgb() == Theme.WarningBg.ToArgb(), "hint hid the warning badge");
                        int ink = 0;
                        for (int x = 0; x < width - 96; x++) for (int y = bar.Top; y < bar.Bottom; y++)
                        {
                            Color c = frame.GetPixel(x, y);
                            if (c.B > c.R + 65 && c.B > c.G + 40) ink++;
                        }
                        if (width == 1000) fullHint = ink;
                        Check(ink > 0 && ink >= fullHint * 0.95, "long warning hid the file hint at " + width);
                    }
                }
                Dictionary<string, string> types = (Dictionary<string, string>)Field(viewer, "typeNames");
                for (int i = 0; i < 1000; i++) Call(viewer, "TypeText", new ArchiveEntryInfo { Name = "file.ext" + i });
                Check(types.Count <= 256 && (string)Call(viewer, "TypeText", new ArchiveEntryInfo { Name = "file.ext999" }) == "EXT999 文件", "type cache grew beyond limit");
            }
        }

        private static void ArchiveSortSpeed()
        {
            string path = Path.Combine(root, "sort-speed.zip");
            string[] extensions = { ".txt", ".jpg", ".pdf", ".docx", ".md", ".zip", ".mp3", ".png" };
            using (FileStream stream = File.Create(path))
            using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Create))
                for (int i = 0; i < 60000; i++) zip.CreateEntry("file" + i + extensions[i % 8], CompressionLevel.NoCompression);
            using (Form form = new Form())
            using (ArchiveViewerControl viewer = new ArchiveViewerControl())
            {
                form.Controls.Add(viewer); viewer.Size = new Size(900, 600);
                IntPtr handle = form.Handle; handle = viewer.Handle;
                viewer.Open(new List<string> { path }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                List<ArchiveEntryInfo> rows = (List<ArchiveEntryInfo>)Field(viewer, "rows");
                ListView list = (ListView)Field(viewer, "list");
                handle = list.Handle;
                ArchiveEntryInfo selected = rows[427];
                bool first = true;
                foreach (int column in new int[] { 2, 2, 1, 3, 0, 0 })
                {
                    Stopwatch elapsed = Stopwatch.StartNew();
                    Call(viewer, "SortBy", column);
                    long ms = elapsed.ElapsedMilliseconds;
                    if (first)
                    {
                        Check((bool)Field(viewer, "sorting"), "type sort ran synchronously");
                        list.SelectedIndices.Clear(); list.SelectedIndices.Add(427);
                    }
                    else Check(!(bool)Field(viewer, "sorting"), "repeated type click restarted work");
                    Pump(delegate { return !(bool)Field(viewer, "sorting"); });
                    Console.WriteLine("  SortBy(" + column + ") 60k rows: UI " + ms + " ms, total " + elapsed.ElapsedMilliseconds + " ms");
                    Check(ms < 1000, "sorting 60k rows stalled the UI for " + ms + " ms");
                    Check(rows.Count == 60000 && rows[list.SelectedIndices[0]] == selected, "rows or latest selection lost by sort");
                    if (column == 2)
                    {
                        Check((int)Field(viewer, "sortColumn") == 2, "type sort failed");
                        string previous = null;
                        Dictionary<string, string> types = (Dictionary<string, string>)Field(viewer, "typeNames");
                        foreach (ArchiveEntryInfo entry in rows)
                        {
                            string type = types[ArchiveViewerControl.Extension(entry)];
                            int cmp = string.Compare(previous, type, StringComparison.CurrentCulture);
                            Check(previous == null || (first ? cmp <= 0 : cmp >= 0), "type order incorrect");
                            previous = type;
                        }
                    }
                    first = false;
                }
                Call(viewer, "SortBy", 2); Call(viewer, "SortBy", 2);
                Pump(delegate { return !(bool)Field(viewer, "sorting"); });
                Check((bool)Field(viewer, "sortDescending") && (int)Field(viewer, "sortColumn") == 2, "lost direction during sort");
                Call(viewer, "SortBy", 0); Call(viewer, "SortBy", 2); Call(viewer, "SortBy", 0);
                Check(!(bool)Field(viewer, "sorting") && rows[0].Name == "file0.txt", "late sort after switching columns");
                Call(viewer, "SortBy", 2);
                string small = MakeZip("after-sort.zip", null, new[] { new[] { "only.txt", "a" } });
                viewer.Open(new List<string> { small }, 0);
                Pump(delegate { return !(bool)Field(viewer, "loading"); });
                Check(!(bool)Field(viewer, "sorting") && rows.Count == 1 && rows[0].Name == "only.txt", "stale rows after switch");
                viewer.ClosePreview();
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct HDITEM
        {
            public uint mask; public int cxy; public IntPtr pszText; public IntPtr hbm; public int cchTextMax; public int fmt;
            public IntPtr lParam; public int iImage; public int iOrder; public uint type; public IntPtr pvFilter; public uint state;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref HDITEM lParam);
        /// <summary>列头的排序箭头标志：0x400 升序，0x200 降序，0 无。</summary>
        private static int HeaderFormat(ListView list, int column)
        {
            IntPtr header = SendMessage(list.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
            HDITEM item = new HDITEM { mask = 0x4 };                                        // HDI_FORMAT
            Check(SendMessage(header, 0x120B, (IntPtr)column, ref item) != IntPtr.Zero, "HDM_GETITEM failed");
            return item.fmt & 0x0600;
        }

        private static void PickerSerial()
        {
            using (ManualResetEvent started = new ManualResetEvent(false))
            using (ManualResetEvent release = new ManualResetEvent(false))
            using (Owner owner = new Owner())
            {
                List<string> shown = new List<string>(); int active = 0, errors = 0, heartbeat = 0;
                using (OpenWithQueue queue = new OpenWithQueue(delegate(string path)
                {
                    Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "picker thread is not STA");
                    Check(Interlocked.Increment(ref active) == 1, "overlapping pickers");
                    lock (shown) shown.Add(path);
                    if (path == "first") { started.Set(); release.WaitOne(); }
                    Interlocked.Decrement(ref active);
                    return true;
                }, delegate { Interlocked.Increment(ref errors); }))
                {
                    Check(queue.Enqueue("first") && started.WaitOne(5000), "first picker did not start");
                    Check(queue.Enqueue("FIRST") && queue.Enqueue("second") && queue.Enqueue("third"), "enqueue failed");
                    IntPtr handle = owner.Handle;
                    owner.BeginInvoke((Action)delegate { heartbeat++; });
                    Pump(delegate { return heartbeat == 1; });
                    lock (shown) Check(shown.Count == 1, "pending picker opened too soon");
                    release.Set();
                    Pump(delegate { return !(bool)Field(queue, "running"); });
                    lock (shown) Check(string.Join(",", shown.ToArray()) == "first,second,third", "order or duplicate");
                    Check(errors == 0 && active == 0, "picker worker failed");
                }
            }
        }

        private static void PickerCancellation()
        {
            using (ManualResetEvent started = new ManualResetEvent(false))
            using (ManualResetEvent release = new ManualResetEvent(false))
            {
                int calls = 0;
                using (OpenWithQueue queue = new OpenWithQueue(delegate(string path)
                {
                    Interlocked.Increment(ref calls);
                    if (path == "cancel") { started.Set(); release.WaitOne(); return false; }
                    return true;
                }, null))
                {
                    Check(queue.Enqueue("cancel") && started.WaitOne(5000), "picker did not start");
                    queue.Enqueue("skipped1"); queue.Enqueue("skipped2");
                    release.Set(); Pump(delegate { return !(bool)Field(queue, "running"); });
                    Check(calls == 1, "cancelled batch continued");
                    Check(queue.Enqueue("retry"), "retry rejected");
                    Pump(delegate { return !(bool)Field(queue, "running"); });
                    Check(calls == 2, "retry did not run");
                }
            }
        }

        private static void PickerBounds()
        {
            using (ManualResetEvent started = new ManualResetEvent(false))
            using (ManualResetEvent release = new ManualResetEvent(false))
            {
                int calls = 0;
                OpenWithQueue queue = new OpenWithQueue(delegate
                {
                    Interlocked.Increment(ref calls); started.Set(); release.WaitOne(); return true;
                }, null);
                Check(queue.Enqueue("first") && started.WaitOne(5000), "picker did not start");
                for (int i = 0; i < 255; i++) Check(queue.Enqueue("pending" + i), "queue filled prematurely");
                Check(!queue.Enqueue("overflow") && queue.Enqueue("first"), "queue bound or dedup");
                queue.Dispose(); release.Set();
                Pump(delegate { return !(bool)Field(queue, "running"); });
                Check(calls == 1 && !queue.Enqueue("after disposal"), "disposed queue continued");
            }
            int errors = 0, attempts = 0;
            using (OpenWithQueue queue = new OpenWithQueue(delegate
            {
                if (Interlocked.Increment(ref attempts) == 1) throw new IOException("fixture");
                return true;
            }, delegate { Interlocked.Increment(ref errors); }))
            {
                queue.Enqueue("error"); Pump(delegate { return !(bool)Field(queue, "running"); });
                Check(errors == 1, "error not reported");
                queue.Enqueue("retry"); Pump(delegate { return !(bool)Field(queue, "running"); });
                Check(attempts == 2 && errors == 1, "failed picker could not retry");
            }
        }
    }
}
