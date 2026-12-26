using MvCodeReaderSDKNet;
using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Logging;
using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Infrastructure.Hardware.BarcodeScan.Hikvision
{
    /// <summary>
    /// 基于海康官方 MvCodeReaderSDK 托管封装（<see cref="MvCodeReader"/>，MvCodeReaderSDK.Net.dll）的条码扫描枪实现。
    /// <para>与同目录下其他扫码枪实现并列，均继承 <see cref="BaseBarcodeScan"/>。
    /// 直接引用官方托管 SDK（DLL 位于仓库根目录 DLL\MvCodeReaderSDK.Net.dll，来自随 SDK 发布的
    /// C:\Users\26040\Desktop\C#\BasicDemo\bin\win64），由官方封装负责结构体 Marshal，
    /// 避免手写 P/Invoke 时对未公开结构体字段（保留字节长度等）的猜测风险。</para>
    /// <para>取帧方式采用官方 Demo 中的图像回调 <see cref="MvCodeReader.cbOutputEx2delegate"/>
    /// （<c>MV_CODEREADER_RegisterImageCallBackEx2_NET</c>），而非后台轮询线程。</para>
    /// <para>⚠️ 部署要求：MvCodeReaderSDK.Net.dll 内部仍会 P/Invoke 原生 MvCodeReaderCtrl.dll，
    /// 需将 SDK 目录 win64 下的 MvCodeReaderCtrl.dll 及其依赖库一并复制到程序输出目录，否则运行时加载失败。</para>
    /// </summary>
    public class MvCodeReaderBarcodeScan : BaseBarcodeScan
    {
        /// <summary>
        /// 构造海康 MvCodeReaderSDK 扫码枪。
        /// </summary>
        /// <param name="ip">读码器 IP 地址（用于从枚举结果中选定设备）。</param>
        /// <param name="timeoutms">单次触发取码超时（毫秒）。</param>
        /// <param name="deviceId">设备唯一标识。</param>
        /// <param name="deviceName">设备名称。</param>
        /// <param name="isSimulated">是否仿真模式。</param>
        /// <param name="logger">日志服务。</param>
        /// <param name="defaultUserSet">连接时加载的用户参数组序号（0=出厂默认，1~3=用户参数1~3，因型号而异），默认用户参数1；小于 0 表示连接时不加载。</param>
        public MvCodeReaderBarcodeScan(string ip, int timeoutms, string deviceId, string deviceName, bool isSimulated, ILogService logger, int defaultUserSet = 1)
            : base(deviceId: deviceId, deviceName: deviceName, isSimulated: isSimulated, logger: logger)
        {
            IPAdress = ip ?? string.Empty;
            TimeOutMs = timeoutms > 0 ? timeoutms : 5000;
            DefaultUserSet = defaultUserSet;
        }

        /// <summary>连接时加载的用户参数组序号；小于 0 表示连接时不加载，沿用设备当前参数。</summary>
        public int DefaultUserSet { get; }

        /// <summary>最近一次成功加载的用户参数组序号；未加载过为 -1。</summary>
        public int CurrentUserSet { get; private set; } = -1;

        /// <summary>读码器 IP 地址。</summary>
        public override string IPAdress { get; }

        /// <summary>
        /// 触发端口（本 SDK 不基于端口通信，固定返回 0，仅为满足 <see cref="BaseBarcodeScan"/> 抽象成员）。
        /// </summary>
        public override int TiggerPort => 0;

        /// <summary>
        /// 用户端口（本 SDK 不基于端口通信，固定返回 0，仅为满足 <see cref="BaseBarcodeScan"/> 抽象成员）。
        /// </summary>
        public override int UserPort => 0;

        /// <summary>单次触发取码超时（毫秒）。</summary>
        public override int TimeOutMs { get; }

        /// <summary>
        /// 多帧等待时长（毫秒）：收到首帧后继续收集同一次触发的后续帧，到时返回条码数最多的那一帧（并列取最早的一帧）。
        /// <para>默认 0：收到首帧立即返回。读码器一次触发输出多帧（多帧采集 / 参数轮询）时首帧可能还没解出条码，需要设为大于 0。</para>
        /// <para>只选帧、不跨帧合并也不去重：同一片上可能贴有内容相同的多张标签，是否重复由业务按位置判断。
        /// 每次触发固定多等这段时间；与取图等待合计不超过 <see cref="TimeOutMs"/>。</para>
        /// </summary>
        public int FrameCollectMs { get; set; }

        /// <summary>
        /// 最近一次触发采集到的全部条码详细信息（一帧可能包含多个条码）。
        /// </summary>
        public IReadOnlyList<BarcodeInfo> LastCodes { get; private set; } = Array.Empty<BarcodeInfo>();

        // 图像数据（LastImageData / LastImageWidth / LastImageHeight / LastImagePixelFormat）
        // 已提升为 IBarcodeScan 接口成员，定义于 BaseBarcodeScan（protected set），此处仅在回调中写入。

        // -------- SDK 设备实例与回调状态 --------

        /// <summary>SDK 设备实例。</summary>
        private MvCodeReader _device;

        /// <summary>是否已 StartGrabbing。</summary>
        private volatile bool _grabbing;

        /// <summary>图像回调委托，必须作为字段持有，防止 GC 回收导致回调时崩溃。</summary>
        private MvCodeReader.cbOutputEx2delegate _imageCallback;

        /// <summary>当前这次触发的收帧会话；为 null 表示没有触发在等待，此时到达的帧只记日志。</summary>
        private volatile TriggerSession? _session;

        /// <summary>触发与切换用户参数互斥：切换期间会停止取流，不允许同时触发。</summary>
        private readonly SemaphoreSlim _operationLock = new SemaphoreSlim(1, 1);

        #region IBarcodeScan

        /// <summary>
        /// 触发扫码：发送软触发并等待图像回调采集到条码，返回条码列表与本次采集到的图像信息。
        /// </summary>
        public override async Task<BarcodeScanResult> Tigger(CancellationToken token = default)
        {
            if (IsSimulated)
                return BarcodeScanResult.Success(new[] { "当前设备模拟模式中，触发测试！" });

            try
            {
                await _operationLock.WaitAsync(token);
            }
            catch (OperationCanceledException ex)
            {
                return BarcodeScanResult.Fail(ex.Message);
            }

            try
            {
                if (_device == null || !_grabbing)
                {
                    HardwareLogger.Debug("海康MvCodeReader扫码枪未连接，无法触发。");
                    return BarcodeScanResult.Fail("海康MvCodeReader扫码枪未连接，无法触发。");
                }

                LastCodes = Array.Empty<BarcodeInfo>();
                // 清掉上一帧图像，避免本次未出图时误返回旧图
                LastImageData = Array.Empty<byte>();
                LastImageWidth = 0;
                LastImageHeight = 0;
                LastImagePixelFormat = BarcodeImagePixelFormat.Unknown;

                ClearScanImages();

                // 必须先建会话再发触发，否则可能漏掉很快到达的首帧
                var triggerTime = DateTime.Now;
                var session = new TriggerSession(keepAll: ImageSave.Mode == BarcodeImageSaveMode.All);
                _session = session;

                int ret = _device.MV_CODEREADER_SetCommandValue_NET("TriggerSoftware");
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                {
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪软触发失败，错误码={ret}。");
                    return BarcodeScanResult.Fail($"海康MvCodeReader扫码枪软触发失败，错误码={ret}。");
                }

                try
                {
                    await session.FirstFrame.WaitAsync(TimeSpan.FromMilliseconds(TimeOutMs), token);
                }
                catch (TimeoutException)
                {
                    // 超时 = 连图像帧都没收到，属于真正的设备/通讯异常
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪[{DeviceName}]触发取图超时（{TimeOutMs}ms），未收到图像帧。");
                    return BarcodeScanResult.Fail($"海康MvCodeReader扫码枪触发取图超时（{TimeOutMs}ms），未收到图像帧。");
                }

                int collectMs = (int)Math.Min(FrameCollectMs, TimeOutMs - session.ElapsedMs);
                if (collectMs > 0)
                    await Task.Delay(collectMs, token);

                // 关闭会话：之后到达的帧不再影响本次结果。条码与图像取自同一帧
                _session = null;
                var (best, frameCount, frames) = session.Complete();

                LastCodes = best.Codes;
                LastImageData = best.ImageData;
                LastImageWidth = best.Width;
                LastImageHeight = best.Height;
                LastImagePixelFormat = best.PixelFormat;

                // 只要收到图像帧就视为触发成功：读到码返回条码列表，未读到码返回空列表，两种情况都带图
                HardwareLogger.Debug($"海康MvCodeReader扫码枪[{DeviceName}]触发完成：耗时 {session.ElapsedMs}ms，共 {frameCount} 帧，" +
                    $"采用帧号 {best.FrameNum}（条码 {best.Codes.Count} 个）{(best.Codes.Count == 0 ? "，本次触发未识别到条码，返回空条码及图像" : string.Empty)}。");

                if (ImageSave.Mode != BarcodeImageSaveMode.Off)
                {
                    RecordScanImages(triggerTime, frames.Select(f => new BarcodeImageFrame(f.ImageData, f.Width, f.Height, f.PixelFormat,
                        f.FrameNum, f.ElapsedMs, f.Codes.Count, ReferenceEquals(f, best))).ToList());
                }

                return BarcodeScanResult.Success(best.Codes, best.ImageData, best.Width, best.Height, best.PixelFormat);
            }
            catch (Exception ex)
            {
                HardwareLogger.Error(ex.Message, ex);
                return BarcodeScanResult.Fail(ex.Message);
            }
            finally
            {
                _session = null;
                _operationLock.Release();
            }
        }

        /// <summary>
        /// 切换用户参数：加载读码器内的用户参数组（GenICam 标准 UserSetSelector/UserSetLoad 节点）。
        /// <para><paramref name="userInfo"/> 为用户参数组序号（0=出厂默认，1~3=用户参数1~3，因型号而异）。</para>
        /// <para>流程：校验序号在设备支持范围内 → 停止取流 → 加载参数组 → 重新设为软触发 → 回读确认 → 恢复取流。
        /// 与 <see cref="Tigger"/> 互斥，切换期间的触发会等待切换完成。</para>
        /// </summary>
        public override async Task<bool> ChangeUserParam(object userInfo, CancellationToken token = default)
        {
            if (IsSimulated)
                return true;

            if (!int.TryParse(userInfo?.ToString(), out int userSet) || userSet < 0)
            {
                HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]切换用户参数失败：用户参数组序号 [{userInfo}] 无效。");
                return false;
            }

            try
            {
                await _operationLock.WaitAsync(token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            try
            {
                if (_device == null)
                {
                    HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]未连接，无法切换用户参数。");
                    return false;
                }

                string? error = await Task.Run(() => SwitchUserSet(userSet));
                if (error != null)
                {
                    HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]切换用户参数{userSet}失败：{error}");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]切换用户参数{userSet}异常：{ex.Message}", ex);
                return false;
            }
            finally
            {
                _operationLock.Release();
            }
        }

        #endregion

        #region BaseDevice 钩子

        /// <summary>
        /// 内部连接：枚举设备 → 选定目标 → 创建句柄 → 打开 → 注册图像回调
        /// → 设置软触发模式 → 开始取流。
        /// <para>全程操作局部实例，全部成功后才赋给 <see cref="_device"/>；任一步失败只清理本次创建的实例，
        /// 不会销毁或覆盖字段里已有的句柄。</para>
        /// </summary>
        protected override async Task<bool> InternalConnectAsync(CancellationToken token)
        {
            return await Task.Run(() =>
            {
                // 残留句柄（理论上不应出现）先释放，否则设备被本进程独占，新句柄打开必然失败
                if (_device != null)
                {
                    HardwareLogger.Warn($"海康MvCodeReader扫码枪[{DeviceName}]连接前发现残留句柄，先释放。");
                    CloseAndDestroy();
                }

                var devList = new MvCodeReader.MV_CODEREADER_DEVICE_INFO_LIST();
                int ret = MvCodeReader.MV_CODEREADER_EnumDevices_NET(ref devList, MvCodeReader.MV_CODEREADER_GIGE_DEVICE);
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                {
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪枚举设备失败，错误码={ret}。");
                    return false;
                }

                if (devList.nDeviceNum == 0)
                {
                    HardwareLogger.Debug("海康MvCodeReader扫码枪未发现任何在线读码器。");
                    return false;
                }

                if (!TrySelectDevice(devList, out MvCodeReader.MV_CODEREADER_DEVICE_INFO stDevInfo))
                    return false;

                var device = new MvCodeReader();

                ret = device.MV_CODEREADER_CreateHandle_NET(ref stDevInfo);
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                {
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪创建句柄失败，错误码={ret}。");
                    return false;
                }

                ret = device.MV_CODEREADER_OpenDevice_NET();
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                {
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪打开设备失败，错误码={ret}。");
                    ReleaseDevice(device, opened: false);
                    return false;
                }

                // 委托必须由字段持有防 GC；回调要到 StartGrabbing 后才会触发
                var callback = new MvCodeReader.cbOutputEx2delegate(OnImageCallback);
                ret = device.MV_CODEREADER_RegisterImageCallBackEx2_NET(callback, IntPtr.Zero);
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                {
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪注册图像回调失败，错误码={ret}。");
                    ReleaseDevice(device, opened: true);
                    return false;
                }
                _imageCallback = callback;

                // 取流前加载默认用户参数组（内含重新设为软触发）；加载失败不连接，避免以错误的读码参数生产
                if (DefaultUserSet >= 0)
                {
                    string? error = LoadUserSet(device, DefaultUserSet);
                    if (error != null)
                    {
                        HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]连接时加载用户参数{DefaultUserSet}失败：{error}");
                        ReleaseDevice(device, opened: true);
                        return false;
                    }
                }
                else
                {
                    ApplySoftwareTrigger(device);
                }

                ret = device.MV_CODEREADER_StartGrabbing_NET();
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                {
                    HardwareLogger.Debug($"海康MvCodeReader扫码枪开始取流失败，错误码={ret}。");
                    ReleaseDevice(device, opened: true);
                    return false;
                }

                _device = device;
                _grabbing = true;
                return true;
            }, token);
        }

        /// <summary>内部断开：停止取流 → 关闭设备 → 销毁句柄。</summary>
        protected override async Task InternalDisconnectAsync()
        {
            await Task.Run(() => CloseAndDestroy());
        }

        /// <summary>内部复位：读码器无机械复位，置空即可。</summary>
        protected override Task InternalResetAsync(CancellationToken token)
            => Task.CompletedTask;

        /// <summary>
        /// 内部健康检查：设备实例与取流状态即代表连接是否存活。
        /// 连接类报警，使用 <see cref="BaseDevice.UpdateAutoClearableHealth"/> 自动防抖消除。
        /// </summary>
        protected override Task InternalCheckHealthAsync(CancellationToken token)
        {
            if (!IsSimulated)
            {
                bool faulted = _device == null || !_grabbing;
                UpdateAutoClearableHealth(faulted, AlarmCodes.Hardware.BarcodeScannerHeartbeatTimeout,
                    $"海康MvCodeReader扫码枪[{DeviceName}]连接中断（设备={_device != null}, 取流={_grabbing}）");
            }

            return Task.CompletedTask;
        }

        #endregion

        #region 私有辅助：用户参数组

        /// <summary>
        /// 在取流状态下切换用户参数组：先停止取流，加载完成后恢复取流（加载失败也恢复，保证扫码枪可继续使用）。
        /// </summary>
        /// <returns>成功返回 null，失败返回原因</returns>
        private string? SwitchUserSet(int userSet)
        {
            bool wasGrabbing = _grabbing;
            if (wasGrabbing)
            {
                int ret = _device.MV_CODEREADER_StopGrabbing_NET();
                if (ret != MvCodeReader.MV_CODEREADER_OK)
                    return $"停止取流失败，错误码={ret}，未切换。";
                _grabbing = false;
            }

            string? error;
            try
            {
                error = LoadUserSet(_device, userSet);
            }
            catch (Exception ex)
            {
                error = $"加载异常：{ex.Message}";
            }

            if (wasGrabbing)
            {
                int ret = _device.MV_CODEREADER_StartGrabbing_NET();
                if (ret == MvCodeReader.MV_CODEREADER_OK)
                    _grabbing = true;
                else
                    error = $"{error ?? "参数已加载"}；恢复取流失败，错误码={ret}，扫码枪需重新连接。";
            }
            return error;
        }

        /// <summary>
        /// 加载用户参数组（调用方保证未在取流）：校验序号在设备支持范围内 → 加载 → 重新设为软触发 → 回读确认。
        /// </summary>
        /// <returns>成功返回 null，失败返回原因</returns>
        private string? LoadUserSet(MvCodeReader device, int userSet)
        {
            var selector = new MvCodeReader.MV_CODEREADER_ENUMVALUE();
            int ret = device.MV_CODEREADER_GetEnumValue_NET("UserSetSelector", ref selector);
            if (ret != MvCodeReader.MV_CODEREADER_OK)
                return $"读取用户参数组列表失败，错误码={ret}（设备可能不支持 UserSetSelector 节点）。";

            uint[] supported = (selector.nSupportValue ?? Array.Empty<uint>()).Take((int)selector.nSupportedNum).ToArray();
            if (!supported.Contains((uint)userSet))
                return $"设备不支持用户参数组 {userSet}，可选值：[{string.Join(", ", supported)}]。";

            ret = device.MV_CODEREADER_SetEnumValue_NET("UserSetSelector", (uint)userSet);
            if (ret != MvCodeReader.MV_CODEREADER_OK)
                return $"选择用户参数组失败，错误码={ret}。";

            ret = device.MV_CODEREADER_SetCommandValue_NET("UserSetLoad");
            if (ret != MvCodeReader.MV_CODEREADER_OK)
                return $"加载用户参数组失败，错误码={ret}。";

            // 参数组内可能保存了其他触发方式，加载后必须重新设回软触发，否则 Tigger 会一直超时
            ret = ApplySoftwareTrigger(device);
            if (ret != MvCodeReader.MV_CODEREADER_OK)
                return $"参数组已加载，但设置软触发失败，错误码={ret}。";

            var check = new MvCodeReader.MV_CODEREADER_ENUMVALUE();
            ret = device.MV_CODEREADER_GetEnumValue_NET("UserSetSelector", ref check);
            if (ret != MvCodeReader.MV_CODEREADER_OK || check.nCurValue != (uint)userSet)
                return $"回读确认失败（错误码={ret}，当前参数组={check.nCurValue}）。";

            CurrentUserSet = userSet;
            HardwareLogger.Info($"海康MvCodeReader扫码枪[{DeviceName}]已加载用户参数{userSet}。");
            return null;
        }

        /// <summary>设为软触发模式（触发模式开 + 触发源软件），返回首个失败的错误码，全部成功返回 OK。</summary>
        private static int ApplySoftwareTrigger(MvCodeReader device)
        {
            int ret = device.MV_CODEREADER_SetEnumValue_NET("TriggerMode", (uint)MvCodeReader.MV_CODEREADER_TRIGGER_MODE.MV_CODEREADER_TRIGGER_MODE_ON);
            if (ret != MvCodeReader.MV_CODEREADER_OK)
                return ret;
            return device.MV_CODEREADER_SetEnumValue_NET("TriggerSource", (uint)MvCodeReader.MV_CODEREADER_TRIGGER_SOURCE.MV_CODEREADER_TRIGGER_SOURCE_SOFTWARE);
        }

        #endregion

        #region 私有辅助：图像回调

        /// <summary>
        /// 图像回调：解析本帧的图像与全部条码，放入当前触发的收帧会话。
        /// 官方托管封装已完成结构体 Marshal（含定长数组），此处直接整体 PtrToStructure，无需手工按偏移解析。
        /// <para>只要拿到有效图像帧就入会话，未读到码时条码为空集合，由 <see cref="Tigger"/> 选帧返回。
        /// 没有触发在等待时到达的帧（上一次触发的迟到帧）只记日志、不影响任何结果。</para>
        /// </summary>
        private void OnImageCallback(IntPtr pData, IntPtr pstFrameInfoEx2, IntPtr pUser)
        {
            try
            {
                // 进回调先取会话：解析期间会话可能已结束，不能把本帧算进下一次触发
                var session = _session;

                if (pData == IntPtr.Zero || pstFrameInfoEx2 == IntPtr.Zero)
                    return;

                var frameInfo = (MvCodeReader.MV_CODEREADER_IMAGE_OUT_INFO_EX2)Marshal.PtrToStructure(
                    pstFrameInfoEx2, typeof(MvCodeReader.MV_CODEREADER_IMAGE_OUT_INFO_EX2));

                if (frameInfo.nFrameLen <= 0)
                    return;

                // 条码解析失败不丢图：仍按空码帧处理
                IReadOnlyList<BarcodeInfo> codes = Array.Empty<BarcodeInfo>();
                var codeLog = new System.Text.StringBuilder();
                try
                {
                    codes = ParseCodes(frameInfo, codeLog);
                }
                catch (Exception ex)
                {
                    HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]解析条码异常（帧号 {frameInfo.nFrameNum}）：{ex.Message}", ex);
                }

                bool accepted = false;
                if (session != null)
                {
                    int frameLen = (int)frameInfo.nFrameLen;
                    byte[] imageData = new byte[frameLen];
                    Marshal.Copy(pData, imageData, 0, frameLen);

                    accepted = session.TryAdd(new CapturedFrame(codes, imageData, frameInfo.nWidth, frameInfo.nHeight,
                        MapPixelFormat(frameInfo.enPixelType), frameInfo.nFrameNum, session.ElapsedMs));
                }

                HardwareLogger.Debug($"海康MvCodeReader扫码枪[{DeviceName}]收到帧：帧号 {frameInfo.nFrameNum}，触发序号 {frameInfo.nTriggerIndex}，" +
                    $"读到标志 {frameInfo.bIsGetCode}，条码 {codes.Count} 个，相机处理 {frameInfo.nImageCost}ms，图像 {frameInfo.nFrameLen} 字节，" +
                    $"{frameInfo.nWidth}x{frameInfo.nHeight} {frameInfo.enPixelType}，对焦评分 {frameInfo.nFocusScore}，误触发标志 {frameInfo.bFlaseTrigger}，" +
                    $"通道 {frameInfo.nChannelID}，事件 {frameInfo.nEventID}，设备时间戳 {((ulong)frameInfo.nTimeStampHigh << 32) | frameInfo.nTimeStampLow}，" +
                    (accepted ? $"距触发 {session!.ElapsedMs}ms" : "到达时本次触发已结束，未采用") + codeLog);
            }
            catch (Exception ex)
            {
                HardwareLogger.Error($"海康MvCodeReader扫码枪[{DeviceName}]处理图像回调异常：{ex.Message}", ex);
            }
        }

        /// <summary>解析一帧内的全部条码；内容相同的条码原样保留，不去重。设备返回的每个条码（含内容为空被跳过的）都写入 <paramref name="log"/>。</summary>
        private static IReadOnlyList<BarcodeInfo> ParseCodes(MvCodeReader.MV_CODEREADER_IMAGE_OUT_INFO_EX2 frameInfo, System.Text.StringBuilder log)
        {
            if (!frameInfo.bIsGetCode || frameInfo.UnparsedBcrList.pstCodeListEx2 == IntPtr.Zero)
                return Array.Empty<BarcodeInfo>();

            var bcrResult = (MvCodeReader.MV_CODEREADER_RESULT_BCR_EX2)Marshal.PtrToStructure(
                frameInfo.UnparsedBcrList.pstCodeListEx2, typeof(MvCodeReader.MV_CODEREADER_RESULT_BCR_EX2));

            if (bcrResult.nCodeNum <= 0 || bcrResult.stBcrInfoEx2 == null)
                return Array.Empty<BarcodeInfo>();

            var codes = new List<BarcodeInfo>((int)bcrResult.nCodeNum);
            for (int i = 0; i < bcrResult.nCodeNum && i < bcrResult.stBcrInfoEx2.Length; i++)
            {
                var bcrInfo = bcrResult.stBcrInfoEx2[i];
                string code = DecodeCodeString(bcrInfo.chCode, (int)bcrInfo.nLen);
                var quality = bcrInfo.stCodeQuality;
                log.AppendLine().Append($"    条码{i + 1}/{bcrResult.nCodeNum}：[{ToLogText(code)}] 长度 {bcrInfo.nLen}，类型 {(MvCodeReader.MV_CODEREADER_CODE_TYPE)bcrInfo.nBarType}，" +
                    $"角点 {string.Join(" ", (bcrInfo.pt ?? []).Select(p => $"({p.x},{p.y})"))}，角度 {bcrInfo.nAngle / 10.0:F1}，" +
                    $"读码评分 {bcrInfo.nIDRScore}，质量 {(bcrInfo.bIsGetQuality ? $"总 {quality.nOverQuality} 解码 {quality.nDeCode} 对比度 {quality.nSCGrade} 调制 {quality.nModGrade}" : "未评级")}，" +
                    $"清晰度 {bcrInfo.sSharpness}，PPM {bcrInfo.sPPM}，出现次数 {bcrInfo.sAppearCount}，算法耗时 {bcrInfo.sAlgoCost}ms，总耗时 {bcrInfo.nTotalProcCost}ms" +
                    (string.IsNullOrEmpty(code) ? "（内容为空，已忽略）" : string.Empty));
                if (string.IsNullOrEmpty(code))
                    continue;

                codes.Add(new BarcodeInfo
                {
                    Code = code,
                    BarType = MapBarType((MvCodeReader.MV_CODEREADER_CODE_TYPE)bcrInfo.nBarType),
                    Position = MapPosition(bcrInfo.pt),
                    Angle = bcrInfo.nAngle / 10.0,
                    QualityScore = bcrInfo.stCodeQuality.nOverQuality,
                    ReadScore = (int)bcrInfo.nIDRScore
                });
            }

            return codes;
        }

        /// <summary>一帧的图像与条码（始终成对，不跨帧拼接）。</summary>
        private sealed record CapturedFrame(IReadOnlyList<BarcodeInfo> Codes, byte[] ImageData, int Width, int Height,
            BarcodeImagePixelFormat PixelFormat, uint FrameNum, long ElapsedMs);

        /// <summary>一次触发的收帧会话：选出条码数最多的一帧，结束后不再接收新帧。</summary>
        private sealed class TriggerSession
        {
            private readonly object _sync = new();
            private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();
            private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private CapturedFrame? _best;
            private readonly bool _keepAll;
            private readonly List<CapturedFrame> _frames = new();
            private int _count;
            private bool _completed;

            /// <summary>保存全部帧时最多保留的帧数，防止读码器配置成连续出图时占满内存</summary>
            private const int MaxKeptFrames = 20;

            /// <param name="keepAll">是否保留全部帧（保存全部帧图像时用），否则只保留选中的一帧</param>
            public TriggerSession(bool keepAll) => _keepAll = keepAll;

            /// <summary>收到首帧时完成。</summary>
            public Task FirstFrame => _firstFrame.Task;

            /// <summary>距触发的毫秒数。</summary>
            public long ElapsedMs => _watch.ElapsedMilliseconds;

            /// <summary>放入一帧；会话已结束时返回 false。</summary>
            public bool TryAdd(CapturedFrame frame)
            {
                lock (_sync)
                {
                    if (_completed)
                        return false;
                    _count++;
                    // 条码数相同时保留先到的一帧
                    if (_best == null || frame.Codes.Count > _best.Codes.Count)
                        _best = frame;
                    if (_keepAll && _frames.Count < MaxKeptFrames)
                        _frames.Add(frame);
                }
                _firstFrame.TrySetResult();
                return true;
            }

            /// <summary>结束会话并取出选中的帧（调用前必须已等到首帧）。</summary>
            public (CapturedFrame Best, int Count, IReadOnlyList<CapturedFrame> Frames) Complete()
            {
                lock (_sync)
                {
                    _completed = true;
                    // 超过保留上限后才出现的最佳帧也要包含在内
                    if (!_frames.Contains(_best!))
                        _frames.Add(_best!);
                    return (_best!, _count, _frames);
                }
            }
        }
        /// <summary>将条码原始字节按 UTF-8 解码为字符串，仅截取有效长度并去除首尾空白/结束符。</summary>
        private static string DecodeCodeString(byte[] chCode, int nLen)
        {
            if (chCode == null || chCode.Length == 0 || nLen <= 0)
                return string.Empty;

            int len = Math.Min(nLen, chCode.Length);
            return Encoding.UTF8.GetString(chCode, 0, len).Trim('\0', '\r', '\n', ' ');
        }

        /// <summary>将 SDK 专属像素格式映射为与厂商解耦的通用 <see cref="BarcodeImagePixelFormat"/>。</summary>
        private static BarcodeImagePixelFormat MapPixelFormat(MvCodeReader.MvCodeReaderGvspPixelType sdkPixelType)
        {
            return sdkPixelType switch
            {
                MvCodeReader.MvCodeReaderGvspPixelType.PixelType_CodeReader_Gvsp_Mono8 => BarcodeImagePixelFormat.Mono8,
                MvCodeReader.MvCodeReaderGvspPixelType.PixelType_CodeReader_Gvsp_Jpeg => BarcodeImagePixelFormat.Jpeg,
                _ => BarcodeImagePixelFormat.Unknown
            };
        }

        /// <summary>将 SDK 专属条码类型映射为与厂商解耦的通用 <see cref="BarcodeType"/>。</summary>
        private static BarcodeType MapBarType(MvCodeReader.MV_CODEREADER_CODE_TYPE sdkBarType)
        {
            return sdkBarType switch
            {
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_DM => BarcodeType.DataMatrix,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_QR => BarcodeType.QRCode,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_MICROQR => BarcodeType.MicroQRCode,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_EAN8 => BarcodeType.EAN8,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_UPCE => BarcodeType.UPCE,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_UPCA => BarcodeType.UPCA,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_EAN13 => BarcodeType.EAN13,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_ISBN13 => BarcodeType.ISBN13,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_CODABAR => BarcodeType.Codabar,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_ITF25 => BarcodeType.Interleaved25,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_CODE39 => BarcodeType.Code39,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_CODE93 => BarcodeType.Code93,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_CODE128 => BarcodeType.Code128,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_PDF417 => BarcodeType.PDF417,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_MATRIX25 => BarcodeType.Matrix25,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_MSI => BarcodeType.MSI,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_CODE11 => BarcodeType.Code11,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_INDUSTRIAL25 => BarcodeType.Industrial25,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_CHINAPOST => BarcodeType.ChinaPost,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_ITF14 => BarcodeType.Interleaved14,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_PHARMACODE => BarcodeType.PharmaCode,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_BCR_PHARMACODE2D => BarcodeType.PharmaCode2D,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_ECC140 => BarcodeType.ECC140,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_AZTEC => BarcodeType.Aztec,
                MvCodeReader.MV_CODEREADER_CODE_TYPE.MV_CODEREADER_TDCR_HANXIN => BarcodeType.HanXin,
                _ => BarcodeType.Unknown
            };
        }

        /// <summary>将 SDK 条码角点数组映射为通用 <see cref="BarcodePoint"/> 列表。</summary>
        private static IReadOnlyList<BarcodePoint> MapPosition(MvCodeReader.MV_CODEREADER_POINT_I[] pt)
        {
            if (pt == null || pt.Length == 0)
                return Array.Empty<BarcodePoint>();

            var points = new List<BarcodePoint>(pt.Length);
            foreach (var p in pt)
                points.Add(new BarcodePoint { X = p.x, Y = p.y });
            return points;
        }

        #endregion

        #region 私有辅助：设备选择与清理

        /// <summary>
        /// 从枚举列表中选定目标设备：优先按 IP 匹配 GigE 设备，
        /// 命中失败或无法解析 IP 时回退到第一台并记录警告。
        /// </summary>
        /// <remarks>
        /// 配置了 IP 时必须精确匹配，匹配不到即连接失败，不回退到其他设备——多台读码器的机台上
        /// 回退会让两个工位连到同一台读码器，读到另一个工位的标签。仅未配置 IP 且只在线一台时直接使用该台。
        /// </remarks>
        private bool TrySelectDevice(MvCodeReader.MV_CODEREADER_DEVICE_INFO_LIST devList, out MvCodeReader.MV_CODEREADER_DEVICE_INFO selected)
        {
            selected = default;
            int count = (int)devList.nDeviceNum;
            var onlineIps = new List<string>();

            for (int i = 0; i < count; i++)
            {
                if (devList.pDeviceInfo[i] == IntPtr.Zero)
                    continue;

                var info = (MvCodeReader.MV_CODEREADER_DEVICE_INFO)Marshal.PtrToStructure(
                    devList.pDeviceInfo[i], typeof(MvCodeReader.MV_CODEREADER_DEVICE_INFO));

                if (info.nTLayerType != MvCodeReader.MV_CODEREADER_GIGE_DEVICE)
                    continue;

                IntPtr gigeBuffer = Marshal.UnsafeAddrOfPinnedArrayElement(info.SpecialInfo.stGigEInfo, 0);
                var gigeInfo = (MvCodeReader.MV_CODEREADER_GIGE_DEVICE_INFO)Marshal.PtrToStructure(
                    gigeBuffer, typeof(MvCodeReader.MV_CODEREADER_GIGE_DEVICE_INFO));

                string ip = FormatIp(gigeInfo.nCurrentIp);
                onlineIps.Add(ip);
                if (!string.IsNullOrEmpty(IPAdress) && ip == IPAdress)
                {
                    selected = info;
                    return true;
                }
            }

            if (string.IsNullOrEmpty(IPAdress) && count == 1 && devList.pDeviceInfo[0] != IntPtr.Zero)
            {
                selected = (MvCodeReader.MV_CODEREADER_DEVICE_INFO)Marshal.PtrToStructure(
                    devList.pDeviceInfo[0], typeof(MvCodeReader.MV_CODEREADER_DEVICE_INFO));
                HardwareLogger.Warn($"海康MvCodeReader扫码枪[{DeviceName}]未配置 IP，仅在线一台，直接使用该台。");
                return true;
            }

            HardwareLogger.Error(string.IsNullOrEmpty(IPAdress)
                ? $"海康MvCodeReader扫码枪[{DeviceName}]未配置 IP，且在线 {count} 台无法确定使用哪一台，请配置 IP。在线设备：[{string.Join(", ", onlineIps)}]"
                : $"海康MvCodeReader扫码枪[{DeviceName}]未找到 IP={IPAdress} 的读码器，请检查 IP 配置或网线。在线设备：[{string.Join(", ", onlineIps)}]");
            return false;
        }

        /// <summary>将网络字节序的 32 位整型 IP 格式化为点分十进制字符串。</summary>
        private static string FormatIp(uint ip)
        {
            return $"{(ip >> 24) & 0xFF}.{(ip >> 16) & 0xFF}.{(ip >> 8) & 0xFF}.{ip & 0xFF}";
        }

        /// <summary>停止取流 + 关闭设备 + 销毁句柄的统一清理（针对已赋给字段的当前设备）。</summary>
        private void CloseAndDestroy()
        {
            _grabbing = false;

            MvCodeReader device = _device;
            _device = null;
            if (device != null)
                ReleaseDevice(device, opened: true);

            _imageCallback = null;
        }

        /// <summary>释放指定实例：已打开的先停止取流并关闭，再销毁句柄。不触碰任何字段。</summary>
        private static void ReleaseDevice(MvCodeReader device, bool opened)
        {
            if (opened)
            {
                try { device.MV_CODEREADER_StopGrabbing_NET(); } catch { /* 忽略 */ }
                try { device.MV_CODEREADER_CloseDevice_NET(); } catch { /* 忽略 */ }
            }
            try { device.MV_CODEREADER_DestroyHandle_NET(); } catch { /* 忽略 */ }
        }

        #endregion
    }
}
