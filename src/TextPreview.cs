using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AppManager
{
    internal sealed class TextPreview
    {
        internal const int MaxCharacters = 256 * 1024;
        internal const int MaxFileBytes = 16 * 1024 * 1024;
        public string Content;
        public bool Truncated;
        /// <summary>读取时识别出的编码（含 BOM 信息），保存时按原编码写回。</summary>
        public Encoding Encoding;
        internal FileVersion Version;

        // 时间戳相同也可能换了文件或内容。版本取自读取正文的同一个句柄。
        internal sealed class FileVersion
        {
            internal readonly string Identity;
            internal readonly uint Links;
            private readonly long modified;
            private readonly string hash;

            internal FileVersion(FileStream stream, byte[] raw)
            {
                ByHandleInfo info;
                if (!GetFileInformationByHandle(stream.SafeFileHandle, out info)) throw new IOException("无法核对文件版本。");
                Identity = FileImport.Identity(stream.SafeFileHandle);
                Links = info.Links;
                modified = ((long)info.Write.dwHighDateTime << 32) | (uint)info.Write.dwLowDateTime;
                using (SHA256 sha = SHA256.Create())
                    hash = Convert.ToBase64String(raw == null ? sha.ComputeHash(stream) : sha.ComputeHash(raw));
            }

            internal bool Matches(FileVersion other)
            {
                return other != null && Identity == other.Identity && modified == other.modified && hash == other.hash;
            }

            internal bool SameContent(FileVersion other) { return other != null && hash == other.hash; }
        }

        internal sealed class ChangedException : IOException
        {
            internal readonly FileVersion Actual;
            internal ChangedException(FileVersion actual) : base("文件已在外部发生变化，请重新确认。") { Actual = actual; }
        }
        /// <summary>非空表示只能查看不能编辑（截断显示、编码无法无损写回），内容为提示原因。</summary>
        public string ReadOnlyReason;
        /// <summary>文件混用了 CRLF/LF/CR：保存会统一成一种换行，需要用户确认。</summary>
        public bool MixedNewlines;

        public static TextPreview Read(string path, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            bool readOnly = (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
            byte[] raw;
            bool prefixOnly;
            FileVersion version;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long length = stream.Length;
                if (length > MaxFileBytes)
                    throw new InvalidDataException("文本超过 16 MB，请使用外部查看器打开。");
                // UTF-32 每字符最多四字节，另留 BOM 和一个探测字符。未读到文件末尾时绝不允许写回。
                const int maxPreviewBytes = 4 + (MaxCharacters + 1) * 4;
                raw = new byte[Math.Min(length, maxPreviewBytes)];
                int read = 0;
                while (read < raw.Length)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int n = stream.Read(raw, read, Math.Min(65536, raw.Length - read));
                    if (n == 0) break;
                    read += n;
                }
                prefixOnly = read < length || read < stream.Length;
                if (read != raw.Length) Array.Resize(ref raw, read);
                version = prefixOnly ? null : new FileVersion(stream, raw);
            }
            // Detect UTF-8/16/32 BOMs; BOM-less legacy text falls back to the Windows code page.
            bool hasBom = (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
                || (raw.Length >= 2 && ((raw[0] == 0xFF && raw[1] == 0xFE) || (raw[0] == 0xFE && raw[1] == 0xFF)))
                || (raw.Length >= 4 && raw[0] == 0 && raw[1] == 0 && raw[2] == 0xFE && raw[3] == 0xFF);
            TextPreview preview;
            try
            {
                using (MemoryStream stream = new MemoryStream(raw, false))
                    preview = Read(stream, new UTF8Encoding(false, true), cancellation);
            }
            catch (DecoderFallbackException)
            {
                if (hasBom) throw;
                using (MemoryStream stream = new MemoryStream(raw, false))
                    preview = Read(stream, Encoding.Default, cancellation);
            }
            preview.Version = version;
            preview.Truncated |= prefixOnly;
            if (preview.Truncated)
                preview.ReadOnlyReason = "仅预览前 256K 字符，完整内容请外部打开";
            else if (!RoundTrips(raw, preview.Content, preview.Encoding))
                // 系统编码回退或带 BOM 的文件解码时会把非法字节悄悄换成 ?/U+FFFD；
                // 这种内容一旦保存，原始字节就永久丢了，只能只读查看。
                preview.ReadOnlyReason = "编码无法无损识别，已按只读打开，避免保存时改坏原内容";
            else if (readOnly)
                preview.ReadOnlyReason = "文件为只读，已按只读打开；如需编辑请先取消文件的只读属性";
            preview.MixedNewlines = HasMixedNewlines(preview.Content);
            return preview;
        }

        /// <summary>按读取时的编码（含 BOM）重新编码，必须与原始字节完全一致才允许编辑写回。</summary>
        internal static bool RoundTrips(byte[] raw, string content, Encoding encoding)
        {
            if (encoding == null) return false;
            try
            {
                Encoding strict = (Encoding)encoding.Clone();
                strict.EncoderFallback = EncoderFallback.ExceptionFallback;
                byte[] preamble = encoding.GetPreamble();
                byte[] body = strict.GetBytes(content ?? string.Empty);
                if (preamble.Length + body.Length != raw.Length) return false;
                for (int i = 0; i < preamble.Length; i++) if (raw[i] != preamble[i]) return false;
                for (int i = 0; i < body.Length; i++) if (raw[preamble.Length + i] != body[i]) return false;
                return true;
            }
            catch (EncoderFallbackException) { return false; }
        }

        /// <summary>是否同时出现两种及以上换行（CRLF、单独 LF、单独 CR）。</summary>
        internal static bool HasMixedNewlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            bool crlf = false, lf = false, cr = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') { crlf = true; i++; }
                    else cr = true;
                }
                else if (text[i] == '\n') lf = true;
                if ((crlf ? 1 : 0) + (lf ? 1 : 0) + (cr ? 1 : 0) > 1) return true;
            }
            return false;
        }

        private static TextPreview Read(Stream stream, Encoding encoding, CancellationToken cancellation)
        {
            char[] buffer = new char[4096];
            StringBuilder text = new StringBuilder();
            Encoding detected;
            using (StreamReader reader = new StreamReader(stream, encoding, true, 4096, true))
            {
                while (text.Length <= MaxCharacters)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int count = reader.Read(buffer, 0, Math.Min(buffer.Length, MaxCharacters + 1 - text.Length));
                    if (count == 0) break;
                    for (int i = 0; i < count; i++)
                        if (buffer[i] == '\0') throw new InvalidDataException("文件包含非文本内容，请使用外部查看器打开。");
                    text.Append(buffer, 0, count);
                }
                detected = reader.CurrentEncoding;
            }
            cancellation.ThrowIfCancellationRequested();
            bool truncated = text.Length > MaxCharacters;
            if (truncated) text.Length = char.IsHighSurrogate(text[MaxCharacters - 1]) ? MaxCharacters - 1 : MaxCharacters;
            return new TextPreview { Content = text.ToString(), Truncated = truncated, Encoding = detected };
        }

        /// <summary>
        /// 按指定编码（含其 BOM）写回文本：先写同目录临时文件再原子替换，写入中断不会损坏原文件。
        /// 编码无法表示的字符抛出 EncoderFallbackException，由调用方决定是否改用 UTF-8。
        /// </summary>
        public static void Write(string path, string content, Encoding encoding)
        {
            WriteChecked(path, content, encoding, Inspect(path), CancellationToken.None);
        }

        private static FileVersion Inspect(string path)
        {
            try
            {
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (file.Length > MaxFileBytes) throw new IOException("目标文件过大，无法安全替换，请另存为新文件。");
                    return new FileVersion(file, null);
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal static FileVersion WriteChecked(string path, string content, Encoding encoding, FileVersion expected, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Encoding strict = (Encoding)encoding.Clone();
            strict.EncoderFallback = EncoderFallback.ExceptionFallback;
            byte[] preamble = encoding.GetPreamble();
            byte[] body = strict.GetBytes(content ?? string.Empty);
            string parent = Path.GetDirectoryName(Path.GetFullPath(path));
            FileImport.EnsureNoLinks(parent);
            if (expected != null && !File.Exists(path) && Inspect(path) == null) throw new ChangedException(null);
            // 符号链接解析到最终目标再写，保住链接本身；硬链接（多个名字）就地重写：
            // 原子替换会让其它名字继续指向旧内容，静默分叉成两份。
            string target = path;
            if (File.Exists(path) && FileImport.IsNameSurrogateReparsePoint(path, File.GetAttributes(path)))
                target = FileImport.FinalPath(path);
            FileImport.EnsureNoLinks(target);
            // 固定短名：原名接近文件名长度上限时，附加原文件名会让临时文件必然创建失败。
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)),
                ".am-" + Guid.NewGuid().ToString("N") + ".tmp");
            string backup = temp + ".bak";
            bool owned = false;
            try
            {
                using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    stream.Write(preamble, 0, preamble.Length);
                    stream.Write(body, 0, body.Length);
                    stream.Flush(true);
                    if (stream.Length != (long)preamble.Length + body.Length) throw new IOException("临时文件写入不完整。");
                }
                cancel.ThrowIfCancellationRequested();
                FileVersion prepared = Inspect(temp);
                FileImport.EnsureNoLinks(target);
                FileVersion actual = Inspect(target);
                if (expected == null ? actual != null : !expected.Matches(actual)) throw new ChangedException(actual);
                cancel.ThrowIfCancellationRequested();
                if (actual == null) File.Move(temp, target);
                else if (actual.Links > 1) return WriteInPlace(target, actual, temp, prepared, backup, cancel);
                else ReplaceChecked(temp, target, backup, expected);
                owned = false;
                return prepared;
            }
            finally { if (owned) TryDelete(temp); }
        }

        // 只在替换阶段恢复原件。替换前最后一次检查之后仍可能发生写入，核对备份后才能清理。
        internal static void ReplaceChecked(string temp, string target, string backup, FileVersion expected)
        {
            try { File.Replace(temp, target, backup, true); }
            catch
            {
                if (File.Exists(backup) && !File.Exists(target)) File.Move(backup, target);
                throw;
            }
            try
            {
                if (!expected.Matches(Inspect(backup))) throw new IOException("原件发生并发修改。");
            }
            catch (Exception ex)
            {
                throw new IOException("本次编辑已写入，但被替换的文件有变化或无法核实。请先核对保留的副本：" + backup, ex);
            }
            TryDelete(backup);
        }

        // ===== 链接感知 =====

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleInfo info);

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleInfo
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        // 硬链接必须使用同一个独占句柄完成版本核对、备份、写入和回滚。
        private static FileVersion WriteInPlace(string path, FileVersion expected, string temp, FileVersion prepared, string backup, CancellationToken cancel)
        {
            bool cleanup = false;
            try
            {
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                using (FileStream input = File.OpenRead(temp))
                {
                    FileVersion actual = new FileVersion(file, null);
                    if (!expected.Matches(actual)) throw new ChangedException(actual);
                    using (FileStream original = new FileStream(backup, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    {
                        cleanup = true;
                        file.Position = 0;
                        file.CopyTo(original);
                        original.Flush(true);
                        cancel.ThrowIfCancellationRequested();
                        try { ReplaceContent(file, input); }
                        catch
                        {
                            cleanup = false;
                            try { ReplaceContent(file, original); cleanup = true; }
                            catch (Exception ex) { throw new IOException("恢复失败，请从备份找回原件：" + backup, ex); }
                            throw;
                        }
                    }
                }
                FileVersion saved = Inspect(path);
                if (saved == null || saved.Identity != expected.Identity || !prepared.SameContent(saved))
                    throw new IOException("写入后文件又发生变化，请核对原文件并重试。");
                return saved;
            }
            finally { if (cleanup) TryDelete(backup); }
        }

        private static void ReplaceContent(FileStream file, FileStream source)
        {
            file.Position = source.Position = 0;
            source.CopyTo(file);
            file.SetLength(source.Length);
            file.Flush(true);
        }

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
