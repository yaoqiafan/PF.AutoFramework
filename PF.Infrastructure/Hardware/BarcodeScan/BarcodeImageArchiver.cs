using PF.Core.Constants;
using PF.Core.Enums;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Infrastructure.Hardware.BarcodeScan
{
    /// <summary>扫码异常图像的保存方式。</summary>
    public enum BarcodeImageSaveMode
    {
        /// <summary>不保存</summary>
        Off,
        /// <summary>只保存最终采用的那一帧</summary>
        Selected,
        /// <summary>保存本次触发收到的全部帧</summary>
        All,
    }

    /// <summary>扫码异常图像保存配置，由硬件连接参数解析得到。</summary>
    public sealed class BarcodeImageSaveOptions
    {
        /// <summary>默认保存目录</summary>
        public const string DefaultDirectory = @"D:\PF_Logs\BarcodeImages";

        /// <summary>保存方式，默认不保存</summary>
        public BarcodeImageSaveMode Mode { get; init; } = BarcodeImageSaveMode.Off;

        /// <summary>保存根目录，其下按 项目名\扫码枪名\yyyyMMdd 分层</summary>
        public string Directory { get; init; } = DefaultDirectory;

        /// <summary>保留天数，小于等于 0 表示不自动清理</summary>
        public int RetentionDays { get; init; } = 30;

        /// <summary>是否保存读到码的对照图（当天条码数最多的一次，用来和异常图对比）</summary>
        public bool SaveNormalSample { get; init; } = true;

        /// <summary>
        /// 从硬件连接参数解析：ImageSaveMode（Off / Selected / All）、ImageSaveDir、ImageRetentionDays、ImageSaveNormalSample。
        /// 缺少、为空或填写非法时取默认值：存图是辅助功能，不能因为填错而导致设备实例化失败。
        /// </summary>
        /// <param name="parameters">硬件连接参数</param>
        /// <param name="defaultMode">未配置 ImageSaveMode 时的保存方式</param>
        public static BarcodeImageSaveOptions FromParameters(IReadOnlyDictionary<string, string> parameters,
            BarcodeImageSaveMode defaultMode = BarcodeImageSaveMode.Off)
        {
            string Get(string key) => parameters != null && parameters.TryGetValue(key, out var v) ? v?.Trim() ?? string.Empty : string.Empty;

            string dir = Get("ImageSaveDir");
            return new BarcodeImageSaveOptions
            {
                Mode = Enum.TryParse<BarcodeImageSaveMode>(Get("ImageSaveMode"), true, out var mode) && Enum.IsDefined(mode) ? mode : defaultMode,
                Directory = dir.Length == 0 ? DefaultDirectory : dir,
                RetentionDays = int.TryParse(Get("ImageRetentionDays"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) ? days : 30,
                SaveNormalSample = !bool.TryParse(Get("ImageSaveNormalSample"), out var sample) || sample,
            };
        }
    }

    /// <summary>一次触发中的一帧图像。</summary>
    /// <param name="ImageData">图像数据</param>
    /// <param name="Width">宽</param>
    /// <param name="Height">高</param>
    /// <param name="PixelFormat">像素格式</param>
    /// <param name="FrameNum">设备帧号</param>
    /// <param name="ElapsedMs">距触发的毫秒数</param>
    /// <param name="CodeCount">本帧条码数</param>
    /// <param name="IsSelected">是否为最终采用的一帧</param>
    public sealed record BarcodeImageFrame(byte[] ImageData, int Width, int Height, BarcodeImagePixelFormat PixelFormat,
        uint FrameNum, long ElapsedMs, int CodeCount, bool IsSelected);

    /// <summary>
    /// 扫码图像后台保存：调用方只入队、不等待写盘；写入失败、积压过多、磁盘空间不足都只记日志，不影响扫码。
    /// </summary>
    internal sealed class BarcodeImageArchiver
    {
        /// <summary>允许积压的图像总字节数，超过则丢弃新图（防止磁盘变慢时内存一直涨）</summary>
        private const long MaxPendingBytes = 128L * 1024 * 1024;
        /// <summary>磁盘剩余空间低于该值时停止保存</summary>
        private const long MinFreeBytes = 5L * 1024 * 1024 * 1024;

        private sealed record Job(DateTime Time, string Label, int Index, int Total, BarcodeImageFrame Frame);

        private readonly BarcodeImageSaveOptions _options;
        private readonly string _deviceDirectory;
        private readonly Action<string> _warn;
        private readonly ConcurrentQueue<Job> _queue = new();
        private long _pendingBytes;
        private int _draining;
        private DateTime _cleanedDate = DateTime.MinValue;
        private bool _lowSpaceWarned;

        public BarcodeImageArchiver(BarcodeImageSaveOptions options, string deviceName, Action<string> warn)
        {
            _options = options;
            _warn = warn;
            string project = ConstGlobalParam.IsInitialized ? ConstGlobalParam.ProjectName : "Default";
            _deviceDirectory = Path.Combine(options.Directory, SafeName(project), SafeName(deviceName));
        }

        /// <summary>把一次触发的若干帧放入保存队列，立即返回。</summary>
        public void Enqueue(DateTime triggerTime, string label, IReadOnlyList<BarcodeImageFrame> frames, bool selectedOnly)
        {
            for (int i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                if ((selectedOnly && !frame.IsSelected) || frame.ImageData.Length == 0)
                    continue;

                if (Interlocked.Add(ref _pendingBytes, frame.ImageData.Length) > MaxPendingBytes)
                {
                    Interlocked.Add(ref _pendingBytes, -frame.ImageData.Length);
                    _warn("扫码图像保存积压过多，本次图像未保存，请检查保存目录所在磁盘。");
                    break;
                }
                _queue.Enqueue(new Job(triggerTime, label, i + 1, frames.Count, frame));
            }

            StartDrain();
        }

        private void StartDrain()
        {
            // 同一时间只有一个后台任务在写；没有图像时不占线程，设备重载后也没有需要释放的东西
            if (!_queue.IsEmpty && Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
                _ = Task.Run(Drain);
        }

        private void Drain()
        {
            try
            {
                while (_queue.TryDequeue(out var job))
                {
                    try
                    {
                        Write(job);
                    }
                    catch (Exception ex)
                    {
                        _warn($"保存扫码图像失败：{ex.Message}");
                    }
                    finally
                    {
                        Interlocked.Add(ref _pendingBytes, -job.Frame.ImageData.Length);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _draining, 0);
            }
            // 循环退出与标志复位之间可能又有新图入队
            StartDrain();
        }

        private void Write(Job job)
        {
            if (!HasFreeSpace())
                return;

            string dir = Path.Combine(_deviceDirectory, job.Time.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);

            var f = job.Frame;
            string name = $"{job.Time:HHmmssfff}_{SafeName(job.Label)}_第{job.Index}帧共{job.Total}帧_帧号{f.FrameNum}_{f.ElapsedMs}ms_读{f.CodeCount}码{(f.IsSelected ? "_采用" : string.Empty)}";
            switch (f.PixelFormat)
            {
                case BarcodeImagePixelFormat.Jpeg:
                    File.WriteAllBytes(Path.Combine(dir, name + ".jpg"), f.ImageData);
                    break;
                case BarcodeImagePixelFormat.Mono8 when f.Width > 0 && f.Height > 0 && f.ImageData.Length >= (long)f.Width * f.Height:
                    WriteMono8Bmp(Path.Combine(dir, name + ".bmp"), f);
                    break;
                default:
                    // 未知格式保留原始数据，尺寸写进文件名
                    File.WriteAllBytes(Path.Combine(dir, $"{name}_{f.Width}x{f.Height}.raw"), f.ImageData);
                    break;
            }

            if (_cleanedDate != DateTime.Today)
            {
                _cleanedDate = DateTime.Today;
                CleanExpired();
            }
        }

        private bool HasFreeSpace()
        {
            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(_deviceDirectory));
                // 网络路径取不到剩余空间，不拦截
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                    return true;

                if (new DriveInfo(root).AvailableFreeSpace >= MinFreeBytes)
                {
                    _lowSpaceWarned = false;
                    return true;
                }

                if (!_lowSpaceWarned)
                {
                    _lowSpaceWarned = true;
                    _warn($"磁盘 {root} 剩余空间不足 5GB，暂停保存扫码图像。");
                }
                return false;
            }
            catch (Exception ex)
            {
                _warn($"读取扫码图像保存磁盘剩余空间失败，本次图像未保存：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 清理过期图像：只看本扫码枪目录下名称为 yyyyMMdd 的子目录，只删其中的图像文件，目录空了才删目录。
        /// </summary>
        private void CleanExpired()
        {
            if (_options.RetentionDays <= 0)
                return;

            DateTime cutoff = DateTime.Today.AddDays(-Math.Min(_options.RetentionDays, 36500));
            foreach (string dir in Directory.GetDirectories(_deviceDirectory))
            {
                if (!DateTime.TryParseExact(Path.GetFileName(dir), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    || date >= cutoff)
                    continue;

                try
                {
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        if (Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".bmp" or ".raw")
                            File.Delete(file);
                    }
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch (Exception ex)
                {
                    _warn($"清理过期扫码图像 {dir} 失败：{ex.Message}");
                }
            }
        }

        /// <summary>Mono8 原始数据写成 8 位灰度 BMP。高度取负表示自上而下存储。</summary>
        private static void WriteMono8Bmp(string path, BarcodeImageFrame f)
        {
            int stride = (f.Width + 3) & ~3;
            const int headerSize = 14 + 40 + 256 * 4;
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
            using var w = new BinaryWriter(stream);
            w.Write((byte)'B'); w.Write((byte)'M');
            w.Write(headerSize + stride * f.Height); w.Write(0); w.Write(headerSize);
            w.Write(40); w.Write(f.Width); w.Write(-f.Height); w.Write((short)1); w.Write((short)8);
            w.Write(0); w.Write(stride * f.Height); w.Write(0); w.Write(0); w.Write(256); w.Write(0);
            for (int i = 0; i < 256; i++) { w.Write((byte)i); w.Write((byte)i); w.Write((byte)i); w.Write((byte)0); }

            byte[] padding = new byte[stride - f.Width];
            for (int y = 0; y < f.Height; y++)
            {
                w.Write(f.ImageData, y * f.Width, f.Width);
                w.Write(padding);
            }
        }

        /// <summary>替换不能用于文件名的字符并限制长度。</summary>
        private static string SafeName(string? text)
        {
            var invalid = Path.GetInvalidFileNameChars();
            string s = new string((text ?? string.Empty).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (s.Length > 60) s = s[..60];
            return s.Length == 0 ? "未命名" : s;
        }
    }
}