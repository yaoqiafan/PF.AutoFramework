using PF.Core.Models;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PF.Application.Base.Services
{
    /// <summary>资源占用的提示级别，决定显示的颜色。</summary>
    public enum ResourceUsageLevel
    {
        /// <summary>正常。</summary>
        Normal,
        /// <summary>偏高（≥ 80%）。</summary>
        Warning,
        /// <summary>过高（≥ 90%）。</summary>
        Danger
    }

    /// <summary>一项资源的占用情况（CPU / 内存 / 磁盘）。</summary>
    public sealed class ResourceUsage : BindableBase
    {
        private double _percent;
        private ResourceUsageLevel _level;
        private string _ownUsage = string.Empty;
        private string _detail = string.Empty;
        private bool _isAvailable;

        internal ResourceUsage(string name) => Name = name;

        /// <summary>显示名称。</summary>
        public string Name { get; }

        /// <summary>占用率，0～100，取整。</summary>
        public double Percent { get => _percent; private set => SetProperty(ref _percent, value); }

        /// <summary>提示级别。</summary>
        public ResourceUsageLevel Level { get => _level; private set => SetProperty(ref _level, value); }

        /// <summary>本程序自己的占用（CPU、内存有，磁盘为空）。</summary>
        public string OwnUsage { get => _ownUsage; private set => SetProperty(ref _ownUsage, value); }

        /// <summary>悬停时显示的明细。</summary>
        public string Detail { get => _detail; private set => SetProperty(ref _detail, value); }

        /// <summary>是否已取到数据；取不到时界面不显示这一项。</summary>
        public bool IsAvailable { get => _isAvailable; private set => SetProperty(ref _isAvailable, value); }

        // levelPercent 用来定颜色：CPU 传一段时间的平均值，避免瞬间冲高就变色
        internal void Update(double percent, double levelPercent, string ownUsage, string detail)
        {
            Percent = Math.Round(Math.Clamp(percent, 0, 100));
            levelPercent = Math.Round(levelPercent);    // 与显示的数字一致
            Level = levelPercent >= 90 ? ResourceUsageLevel.Danger : levelPercent >= 80 ? ResourceUsageLevel.Warning : ResourceUsageLevel.Normal;
            OwnUsage = ownUsage;
            Detail = detail;
            IsAvailable = true;
        }

        internal void SetUnavailable() => IsAvailable = false;
    }

    /// <summary>
    /// 本机 CPU、内存、磁盘占用采集，供主窗口导航栏底部显示；超限判断由 <see cref="ResourceThresholdWatcher"/> 根据采样结果进行。
    /// <para>在独立的后台定时器里采集，不放进主窗口的设备状态轮询：磁盘有故障时读取可能卡住很久。</para>
    /// </summary>
    public sealed class SystemResourceMonitor : BindableBase, IDisposable
    {
        private const int SampleIntervalMs = 2000;
        private const int DiskEverySamples = 15;    // 磁盘空间变化慢，30 秒读一次
        private const int CpuAverageSamples = 5;    // 颜色按最近 10 秒的平均值

        private const double GB = 1024d * 1024 * 1024;

        private readonly Queue<double> _cpuHistory = new();
        private Timer? _timer;
        private int _sampling;
        private int _readingDisk;
        private int _sampleCount;

        private ulong _lastIdle, _lastTotal;
        private TimeSpan _lastProcessCpu;
        private long _lastTimestamp;
        private double _elapsedSeconds;

        /// <summary>CPU / 内存每次采样后在后台线程调用；须在 <see cref="Start"/> 之前设置。</summary>
        internal ResourceThresholdWatcher? Watcher { get; set; }

        /// <summary>CPU 占用。</summary>
        public ResourceUsage Cpu { get; } = new("CPU");

        /// <summary>物理内存占用。</summary>
        public ResourceUsage Memory { get; } = new("内存");

        private IReadOnlyList<ResourceUsage> _disks = [];
        /// <summary>各本地磁盘的空间占用，按盘符排列。</summary>
        public IReadOnlyList<ResourceUsage> Disks { get => _disks; private set => SetProperty(ref _disks, value); }

        /// <summary>开始采集；已在采集时不重复启动。</summary>
        public void Start() => _timer ??= new Timer(_ => Sample(), null, 0, SampleIntervalMs);

        /// <summary>停止采集。</summary>
        public void Dispose()
        {
            _timer?.Dispose();
            _timer = null;
        }

        private void Sample()
        {
            // 上一次还没采完就跳过这一次
            if (Interlocked.Exchange(ref _sampling, 1) == 1) return;
            try
            {
                using var process = Process.GetCurrentProcess();
                SampleCpu(process);
                SampleMemory(process);
                if (_sampleCount++ % DiskEverySamples == 0 && Interlocked.Exchange(ref _readingDisk, 1) == 0)
                    _ = Task.Run(SampleDisks);
            }
            catch
            {
                // 仅用于显示，取不到就保持上一次的值，不能影响主程序
            }
            finally
            {
                Volatile.Write(ref _sampling, 0);
            }
        }

        private void SampleCpu(Process process)
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user))
            {
                Cpu.SetUnavailable();
                return;
            }

            // kernel 已包含 idle
            var total = kernel + user;
            var processCpu = process.TotalProcessorTime;
            var timestamp = Stopwatch.GetTimestamp();

            if (_lastTotal != 0 && total > _lastTotal)
            {
                var percent = 100d * (1 - (double)(idle - _lastIdle) / (total - _lastTotal));
                _cpuHistory.Enqueue(percent);
                if (_cpuHistory.Count > CpuAverageSamples) _cpuHistory.Dequeue();

                var elapsed = Stopwatch.GetElapsedTime(_lastTimestamp, timestamp).TotalMilliseconds * Environment.ProcessorCount;
                var own = elapsed > 0 ? Math.Clamp(100 * (processCpu - _lastProcessCpu).TotalMilliseconds / elapsed, 0, 100) : 0;
                // 间隔最多按两个采样周期算，电脑休眠的时间不计入持续时间
                _elapsedSeconds = Math.Min(Stopwatch.GetElapsedTime(_lastTimestamp, timestamp).TotalMilliseconds, SampleIntervalMs * 2) / 1000;
                Watcher?.Check(SystemResourceKind.Cpu, _cpuHistory.Average(), $"{own:F1}%", _elapsedSeconds);
                Cpu.Update(percent, _cpuHistory.Average(), $"{own:F1}%",
                    $"整机 CPU：{Math.Clamp(percent, 0, 100):F0}%（近 10 秒平均 {_cpuHistory.Average():F0}%）\n本程序 CPU：{own:F1}%（占整机）\n逻辑处理器：{Environment.ProcessorCount} 个");
            }

            (_lastIdle, _lastTotal, _lastProcessCpu, _lastTimestamp) = (idle, total, processCpu, timestamp);
        }

        private void SampleMemory(Process process)
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
            {
                Memory.SetUnavailable();
                return;
            }

            var used = status.TotalPhysical - status.AvailablePhysical;
            var percent = 100d * used / status.TotalPhysical;
            Watcher?.Check(SystemResourceKind.Memory, percent, $"{process.WorkingSet64 / GB:F2} GB", _elapsedSeconds);
            Memory.Update(percent, percent, $"{process.WorkingSet64 / GB:F2} GB",
                $"整机内存：已用 {used / GB:F1} GB / 共 {status.TotalPhysical / GB:F1} GB\n本程序内存：{process.WorkingSet64 / GB:F2} GB（占整机 {100d * process.WorkingSet64 / status.TotalPhysical:F1}%）");
        }

        private void SampleDisks()
        {
            try
            {
                var disks = new List<ResourceUsage>();
                foreach (var drive in DriveInfo.GetDrives())
                {
                    // 只看本地磁盘：网络盘断开时读取会等很久
                    if (drive.DriveType != DriveType.Fixed) continue;
                    try
                    {
                        if (!drive.IsReady || drive.TotalSize <= 0) continue;
                        var percent = 100d * (drive.TotalSize - drive.TotalFreeSpace) / drive.TotalSize;
                        var name = drive.Name.TrimEnd('\\');
                        var disk = Disks.FirstOrDefault(d => d.Name == name) ?? new ResourceUsage(name);
                        disk.Update(percent, percent, string.Empty,
                            $"磁盘 {name}  剩余 {drive.TotalFreeSpace / GB:F1} GB / 共 {drive.TotalSize / GB:F1} GB");
                        disks.Add(disk);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 单个盘读不到（如加密未解锁）不影响其他盘
                    }
                }

                // 盘没有增减时沿用原来的列表，界面不用重建
                if (!disks.SequenceEqual(Disks)) Disks = disks;
            }
            catch
            {
                // 仅用于显示，取不到就保持上一次的值
            }
            finally
            {
                Volatile.Write(ref _readingDisk, 0);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public ulong TotalPageFile;
            public ulong AvailablePageFile;
            public ulong TotalVirtual;
            public ulong AvailableVirtual;
            public ulong AvailableExtendedVirtual;
        }

        // FILETIME 是两个 32 位数，按 64 位接收在 x64 上等价
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    }
}