using PF.Core.Enums;
using PF.Core.Interfaces.Device.Hardware.BarcodeScan;
using PF.Core.Interfaces.Device.Hardware.Card;
using PF.Core.Interfaces.Logging;
using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PF.Infrastructure.Hardware.BarcodeScan
{
    /// <summary>
    /// 扫码器基类
    /// </summary>
    public abstract class BaseBarcodeScan : BaseDevice, IBarcodeScan
    {
        /// <summary>
        /// 构造扫码器
        /// </summary>
        protected  BaseBarcodeScan(string deviceId, string deviceName, bool isSimulated, ILogService logger) : base(deviceId, deviceName, isSimulated, logger)
        {
            Category = Core.Enums.HardwareCategory.Scanner;
        }

        /// <summary>
        /// IP地址
        /// </summary>
        public abstract string IPAdress { get; }

        /// <summary>
        /// 触发端口
        /// </summary>
        public abstract  int TiggerPort { get; }

        /// <summary>
        /// 用户端口
        /// </summary>
        public abstract    int UserPort{ get; }

        /// <summary>
        /// 超时时间（毫秒）
        /// </summary>
        public abstract  int TimeOutMs { get; }

        /// <summary>
        /// 最近一次触发采集到的原始图像数据。默认实现返回空数组；
        /// 支持图像采集的子类（如 <see cref="Hikvision.MvCodeReaderBarcodeScan"/>）在回调中写入 protected setter。
        /// </summary>
        public byte[] LastImageData { get; protected set; } = Array.Empty<byte>();

        /// <summary>最近一帧图像宽度。默认 0（不支持图像采集）。</summary>
        public int LastImageWidth { get; protected set; }

        /// <summary>最近一帧图像高度。默认 0（不支持图像采集）。</summary>
        public int LastImageHeight { get; protected set; }

        /// <summary>最近一帧图像的像素/编码格式。默认 <see cref="BarcodeImagePixelFormat.Unknown"/>。</summary>
        public BarcodeImagePixelFormat LastImagePixelFormat { get; protected set; }

        /// <summary>
        /// 切换用户参数
        /// </summary>
        public abstract Task<bool> ChangeUserParam(object UserInfo,CancellationToken token = default);
        /// <summary>
        /// 触发扫码：返回本次触发识别到的条码列表与采集到的图像信息，见 <see cref="BarcodeScanResult"/>。
        /// </summary>
        public abstract Task<BarcodeScanResult> Tigger(CancellationToken token = default);

        /// <summary>
        /// 确保图像属性已获取到最新图像并返回是否可用。默认实现不做任何额外通信，
        /// 仅检查 <see cref="LastImageData"/> 是否已有内容（适用于 <see cref="Tigger"/> 内已随读码回调
        /// 一并采集图像的子类，如海康 MvCodeReaderBarcodeScan，以及完全不支持图像采集的子类）。
        /// 需要额外取图操作（如 FTP 拉取）的子类（如基恩士 KeyenceBarcodeScan）应重写本方法。
        /// </summary>
        public virtual Task<bool> FetchLatestImageAsync(CancellationToken token = default)
            => Task.FromResult(LastImageData != null && LastImageData.Length > 0);

        /// <summary>
        /// 在线程池上等待信号，最多 <paramref name="timeoutMs"/> 毫秒；收到信号返回 true，超时返回 false，取消抛 OperationCanceledException。
        /// <para>替代此前的 <c>Task.WhenAny(Task.Run(() =&gt; evt.Wait()), Task.Run(() =&gt; Thread.Sleep(timeout)))</c>：
        /// 那种写法每次都占两个线程池线程——Sleep 线程无论成败都睡满超时，无超时的 Wait 线程在超时后一直挂到下次收到数据。
        /// 扫码频繁、偶尔不应答时线程池被逐渐占满，整个程序的异步操作随之变慢。</para>
        /// </summary>
        protected static Task<bool> WaitSignalAsync(ManualResetEventSlim signal, int timeoutMs, CancellationToken token)
            => Task.Run(() => signal.Wait(timeoutMs, token), token);

        /// <summary>把扫码枪返回的原始文本转成一行日志：控制字符写成 &lt;十六进制&gt;，空内容写明。</summary>
        protected static string ToLogText(string? raw)
            => string.IsNullOrEmpty(raw)
                ? "<空>"
                : string.Concat(raw.Select(c => char.IsControl(c) ? $"<{(int)c:X2}>" : c.ToString()));

        #region 异常图像保存

        /// <summary>一次触发的图像，留到业务校验之后决定是否保存。</summary>
        private sealed class ScanImages
        {
            public required DateTime Time { get; init; }
            public required IReadOnlyList<BarcodeImageFrame> Frames { get; init; }
            public int Saved;
        }

        private BarcodeImageArchiver? _imageArchiver;
        private ScanImages? _lastScan;
        private DateTime _sampleDate;
        private int _sampleCodeCount;

        /// <summary>
        /// 异常图像保存配置，默认不保存。在硬件工厂里赋值：<c>ImageSave = BarcodeImageSaveOptions.FromParameters(cfg.ConnectionParameters)</c>。
        /// 只有触发时能取到图像的扫码枪（目前为海康 SDK 版）有效。
        /// </summary>
        public BarcodeImageSaveOptions ImageSave { get; init; } = new();

        /// <summary>
        /// 保存最近一次触发的图像，供业务判定扫码结果不合格时调用（如条码个数与程式不符）。
        /// 只入队、不等待写盘；未开启保存、没有图像、或该次触发已保存过时返回 false。
        /// </summary>
        /// <param name="reason">原因，写进文件名，如"读1应2"</param>
        public bool SaveLastScanImages(string reason)
        {
            var scan = Volatile.Read(ref _lastScan);
            if (ImageSave.Mode == BarcodeImageSaveMode.Off || scan == null || Interlocked.Exchange(ref scan.Saved, 1) != 0)
                return false;

            Archiver.Enqueue(scan.Time, "异常_" + reason, scan.Frames, ImageSave.Mode == BarcodeImageSaveMode.Selected);
            return true;
        }

        /// <summary>
        /// 子类每次触发完成后登记本次图像：一个条码都没读到时自动保存；读到时按需留对照图。
        /// </summary>
        /// <param name="triggerTime">触发时间</param>
        /// <param name="frames">本次触发的帧，按到达顺序，其中一帧标记为采用</param>
        protected void RecordScanImages(DateTime triggerTime, IReadOnlyList<BarcodeImageFrame> frames)
        {
            if (ImageSave.Mode == BarcodeImageSaveMode.Off || frames.Count == 0)
                return;

            Volatile.Write(ref _lastScan, new ScanImages { Time = triggerTime, Frames = frames });

            int codeCount = frames.FirstOrDefault(f => f.IsSelected)?.CodeCount ?? 0;
            if (codeCount == 0)
            {
                SaveLastScanImages("未读到码");
                return;
            }

            // 对照图每天一张；首张可能没读全，之后读到更多条码时再补一张
            if (_sampleDate != triggerTime.Date)
            {
                _sampleDate = triggerTime.Date;
                _sampleCodeCount = 0;
            }
            if (ImageSave.SaveNormalSample && codeCount > _sampleCodeCount)
            {
                _sampleCodeCount = codeCount;
                Archiver.Enqueue(triggerTime, "对照", frames, selectedOnly: true);
            }
        }

        /// <summary>触发开始时丢弃上一次的图像，避免本次未出图时误存旧图。</summary>
        protected void ClearScanImages() => Volatile.Write(ref _lastScan, null);

        private BarcodeImageArchiver Archiver => LazyInitializer.EnsureInitialized(ref _imageArchiver,
            () => new BarcodeImageArchiver(ImageSave, DeviceName, msg => HardwareLogger.Warn($"[{DeviceName}] {msg}")))!;

        #endregion

    }
}
