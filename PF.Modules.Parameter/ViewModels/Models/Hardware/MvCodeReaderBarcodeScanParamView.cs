using PF.Modules.Parameter.Dialog.Editors;
using System.ComponentModel;

namespace PF.Modules.Parameter.ViewModels.Models.Hardware
{
    /// <summary>
    /// 海康 MvCodeReaderSDK 条码扫描枪参数视图（ImplementationClassName = "MvCodeReaderBarcodeScan"）。
    /// <para>与 HKBarcodeScanParamView（TCP 版，已弃用）的区别：SDK 版不使用端口，
    /// 仅需 IP（设备发现/匹配）与超时时间。读码参数通过标准 GenICam 用户参数组由
    /// ChangeUserParam 加载。</para>
    /// </summary>
    public class MvCodeReaderBarcodeScanParamView : BindableBase
    {
        private string _deviceId;
        /// <summary>获取或设置设备ID</summary>
        [Category("设备基本信息")]
        [DisplayName("设备ID")]
        public string DeviceId
        {
            get => _deviceId;
            set => SetProperty(ref _deviceId, value);
        }

        private string _deviceName;
        /// <summary>获取或设置设备名称</summary>
        [Category("设备基本信息")]
        [DisplayName("设备名称")]
        public string DeviceName
        {
            get => _deviceName;
            set => SetProperty(ref _deviceName, value);
        }

        private bool _isEnabled;
        /// <summary>获取或设置是否启用</summary>
        [Category("设备基本信息")]
        [DisplayName("启用")]
        public bool IsEnabled
        {
            get => _isEnabled;
            set => SetProperty(ref _isEnabled, value);
        }

        private bool _isSimulated;
        /// <summary>获取或设置是否仿真</summary>
        [Category("设备基本信息")]
        [DisplayName("仿真模式")]
        public bool IsSimulated
        {
            get => _isSimulated;
            set => SetProperty(ref _isSimulated, value);
        }

        private string _ip;
        /// <summary>获取或设置读码器IP地址</summary>
        [Category("连接参数")]
        [DisplayName("IP地址")]
        public string IP
        {
            get => _ip;
            set => SetProperty(ref _ip, value);
        }

        private string _timeOutMs;
        /// <summary>获取或设置触发取码超时时间(ms)</summary>
        [Category("连接参数")]
        [DisplayName("超时(ms)")]
        public string TimeOutMs
        {
            get => _timeOutMs;
            set => SetProperty(ref _timeOutMs, value);
        }

        private string _userSet;
        /// <summary>获取或设置连接时加载的用户参数组</summary>
        [Category("连接参数")]
        [DisplayName("用户参数组")]
        [Description("连接时加载的用户参数组：0=出厂默认，1~3=用户参数1~3（因型号而异），-1=不加载；为空默认 1")]
        public string UserSet
        {
            get => _userSet;
            set => SetProperty(ref _userSet, value);
        }

        private string _frameCollectMs;
        /// <summary>获取或设置多帧等待时长(ms)</summary>
        [Category("连接参数")]
        [DisplayName("多帧等待(ms)")]
        [Description("收到首帧后继续等待后续帧的时长，到时取条码数最多的一帧（不合并、不去重）；0=收到首帧立即返回，为空按程序默认值。读码器一次触发输出多帧时设置，每次扫码会多等这段时间")]
        public string FrameCollectMs
        {
            get => _frameCollectMs;
            set => SetProperty(ref _frameCollectMs, value);
        }

        private string _imageSaveMode;
        /// <summary>获取或设置异常图保存方式：空=按程序默认，Off / Selected / All</summary>
        [Category("异常图保存")]
        [DisplayName("保存方式")]
        [Description("没读到条码（或业务判定条码个数不符）时保存图像。仅采用帧=只存最终采用的一帧；全部帧=存本次触发收到的所有帧，排查首帧没码时用")]
        [Editor(typeof(BarcodeImageSaveModePropertyEditor), typeof(BarcodeImageSaveModePropertyEditor))]
        public string ImageSaveMode
        {
            get => _imageSaveMode;
            set => SetProperty(ref _imageSaveMode, value);
        }

        private string _imageSaveDir;
        /// <summary>获取或设置异常图保存目录</summary>
        [Category("异常图保存")]
        [DisplayName("保存目录")]
        [Description(@"为空默认 D:\PF_Logs\BarcodeImages，其下按 项目名\扫码枪名\日期 分层；磁盘剩余不足 5GB 时暂停保存")]
        public string ImageSaveDir
        {
            get => _imageSaveDir;
            set => SetProperty(ref _imageSaveDir, value);
        }

        private string _imageRetentionDays;
        /// <summary>获取或设置异常图保留天数</summary>
        [Category("异常图保存")]
        [DisplayName("保留天数")]
        [Description("为空默认 30 天，0=不自动清理；只清理本功能保存的图像")]
        public string ImageRetentionDays
        {
            get => _imageRetentionDays;
            set => SetProperty(ref _imageRetentionDays, value);
        }

        private bool _imageSaveNormalSample = true;
        /// <summary>获取或设置是否保存正常对照图</summary>
        [Category("异常图保存")]
        [DisplayName("保存对照图")]
        [Description("每天保存一张读到条码的图像，用来和异常图对比；开启异常图保存后有效")]
        public bool ImageSaveNormalSample
        {
            get => _imageSaveNormalSample;
            set => SetProperty(ref _imageSaveNormalSample, value);
        }

        private string _remarks;
        /// <summary>获取或设置备注</summary>
        [Category("设备基本信息")]
        [DisplayName("备注")]
        public string Remarks
        {
            get => _remarks;
            set => SetProperty(ref _remarks, value);
        }
    }
}
