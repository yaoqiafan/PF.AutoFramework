using PF.Core.Constants;
using PF.Core.Entities.Hardware;
using PF.Modules.Parameter.ViewModels.Models.Hardware;
using PF.UI.Infrastructure.Mappers;

namespace PF.Modules.Parameter.Dialog.Mappers.Hardware
{
    /// <summary>
    /// 海康 MvCodeReaderSDK 条码扫描枪参数映射器（ImplementationClassName = "MvCodeReaderBarcodeScan"）。
    /// </summary>
    public class MvCodeReaderBarcodeScanParamViewMapper : ViewDataMapperBase
    {
        /// <summary>检查是否有特定映射</summary>
        protected override bool HasSpecificMapping(object viewInstance, object data)
        {
            if (viewInstance is MvCodeReaderBarcodeScanParamView view && data is HardwareConfig config)
            {
                view.DeviceId    = config.DeviceId;
                view.DeviceName  = config.DeviceName;
                view.IsEnabled   = config.IsEnabled;
                view.IsSimulated = config.IsSimulated;
                view.Remarks     = config.Remarks;

                config.ConnectionParameters.TryGetValue("IP",        out var ip);
                config.ConnectionParameters.TryGetValue("TimeOutMs", out var timeOutMs);
                config.ConnectionParameters.TryGetValue("UserSet",   out var userSet);
                config.ConnectionParameters.TryGetValue("FrameCollectMs", out var frameCollectMs);

                view.IP        = ip        ?? string.Empty;
                view.TimeOutMs = timeOutMs ?? string.Empty;
                view.UserSet   = userSet   ?? "1";
                view.FrameCollectMs = frameCollectMs ?? string.Empty;

                config.ConnectionParameters.TryGetValue("ImageSaveMode",         out var imageSaveMode);
                config.ConnectionParameters.TryGetValue("ImageSaveDir",          out var imageSaveDir);
                config.ConnectionParameters.TryGetValue("ImageRetentionDays",    out var imageRetentionDays);
                config.ConnectionParameters.TryGetValue("ImageSaveNormalSample", out var imageSaveNormalSample);

                view.ImageSaveMode         = imageSaveMode      ?? string.Empty;
                view.ImageSaveDir          = imageSaveDir       ?? string.Empty;
                view.ImageRetentionDays    = imageRetentionDays ?? string.Empty;
                view.ImageSaveNormalSample = !bool.TryParse(imageSaveNormalSample, out var sample) || sample;

                return true;
            }

            return false;
        }

        /// <summary>提取特定数据</summary>
        protected override object ExtractSpecificData(object viewInstance)
        {
            if (viewInstance is MvCodeReaderBarcodeScanParamView view)
            {
                return new HardwareConfig
                {
                    DeviceId              = view.DeviceId,
                    DeviceName            = view.DeviceName,
                    IsEnabled             = view.IsEnabled,
                    IsSimulated           = view.IsSimulated,
                    ParentDeviceId        = string.Empty,
                    Remarks               = view.Remarks,
                    Category              = "ScanCode",
                    ImplementationClassName = HardwareKeys.MvCodeReaderBarcodeScan,
                    ConnectionParameters  = new Dictionary<string, string>
                    {
                        ["IP"]        = view.IP        ?? string.Empty,
                        ["TimeOutMs"] = view.TimeOutMs ?? string.Empty,
                        ["UserSet"]   = string.IsNullOrWhiteSpace(view.UserSet) ? "1" : view.UserSet.Trim(),
                        // 为空也写出：表示按程序默认值
                        ["FrameCollectMs"] = view.FrameCollectMs?.Trim() ?? string.Empty,
                        ["ImageSaveMode"]         = view.ImageSaveMode ?? string.Empty,
                        ["ImageSaveDir"]          = view.ImageSaveDir?.Trim() ?? string.Empty,
                        ["ImageRetentionDays"]    = view.ImageRetentionDays?.Trim() ?? string.Empty,
                        ["ImageSaveNormalSample"] = view.ImageSaveNormalSample.ToString()
                    }
                };
            }

            return null;
        }
    }
}
