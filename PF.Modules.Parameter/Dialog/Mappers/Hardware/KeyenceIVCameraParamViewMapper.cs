using PF.Core.Constants;
using PF.Core.Entities.Hardware;

namespace PF.Modules.Parameter.Dialog.Mappers.Hardware
{
    /// <summary>
    /// 基恩士 IV 系列智能相机参数映射器（ImplementationClassName = "KeyenceIntelligent_IVCamera"），
    /// 字段与 VS 系列相同，只是写回的实现类不同。
    /// </summary>
    public class KeyenceIVCameraParamViewMapper : KeyenceIntelligentCameraParamViewMapper
    {
        /// <summary>提取特定数据</summary>
        protected override object ExtractSpecificData(object viewInstance)
        {
            var data = base.ExtractSpecificData(viewInstance);
            if (data is HardwareConfig config)
                config.ImplementationClassName = HardwareKeys.KeyenceIntelligent_IVCamera;
            return data;
        }
    }
}