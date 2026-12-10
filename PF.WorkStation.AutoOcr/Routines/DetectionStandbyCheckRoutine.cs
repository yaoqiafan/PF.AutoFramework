using PF.Core.Interfaces.Routines;
using PF.Core.Models;
using PF.Infrastructure.Routines;
using PF.WorkStation.AutoOcr.Mechanisms;

namespace PF.WorkStation.AutoOcr.Routines
{
    /// <summary>
    /// 示范例程：检测龙门待机位自检 —— Z 轴抬到安全位 → XY 回待机位 → 触发一次 OCR 相机确认能出结果。
    /// <para>
    /// 用法（调试页）：<c>await routineRunner.RunAsync(new DetectionStandbyCheckRoutine(detectionModule), progress)</c>。
    /// 执行器负责向主控申请占用（期间拒绝初始化 / 启动 / 复位）、门锁、停止 / 急停 / 开门时中止并调用 <see cref="OnAbortAsync"/>；
    /// 调试页不必自己检查整机状态。
    /// </para>
    /// <para>
    /// 多个模组配合的例程（如上料 + 拉料采样、标定"走点 + 找 Mark"）写法相同：构造函数传入用到的模组，
    /// 在 <see cref="ExecuteAsync"/> 里按步调用，<see cref="OnAbortAsync"/> 里把这些模组都停下。
    /// </para>
    /// </summary>
    public sealed class DetectionStandbyCheckRoutine : MachineRoutine
    {
        private readonly WSDetectionModule _detection;

        /// <summary>构造例程。</summary>
        public DetectionStandbyCheckRoutine(WSDetectionModule detection)
            => _detection = detection ?? throw new ArgumentNullException(nameof(detection));

        /// <inheritdoc/>
        public override string Name => "检测龙门待机位自检";

        /// <inheritdoc/>
        protected override async Task<MechResult> ExecuteAsync(IRoutineContext context, CancellationToken token)
        {
            if (!_detection.IsInitialized)
                return MechResult.Fail(string.Empty, "检测模组未初始化，请先初始化模组或整机");

            context.ReportProgress(0, 3);
            context.ReportStatus("Z 轴抬到安全位");
            var r = await _detection.MoveZSafePos(token);
            if (!r) return r;

            context.ReportProgress(1, 3);
            context.ReportStatus("XY 回待机位");
            r = await _detection.MoveInitial(token);
            if (!r) return r;

            context.ReportProgress(2, 3);
            context.ReportStatus("触发 OCR 相机");
            var cam = await _detection.CameraTigger(false, token: token);
            if (!cam.IsSuccess) return cam;

            context.ReportProgress(3, 3);
            context.ReportStatus($"相机返回：{(string.IsNullOrEmpty(cam.Data.OcrText) ? "（空）" : cam.Data.OcrText)}");
            return MechResult.Success();
        }

        /// <summary>失败 / 中止时停下龙门三轴。</summary>
        protected override Task OnAbortAsync() => _detection.StopAsync();
    }
}
