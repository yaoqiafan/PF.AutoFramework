using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PF.Core.Constants
{
    /// <summary>
    /// 导航常量定义
    /// </summary>
    public static class NavigationConstants
    {
        /// <summary>
        /// 对话框导航常量
        /// </summary>
        public static class Dialogs
        {
            /// <summary>自定义对话框基类</summary>
            public const string CustomDialogBase = nameof(CustomDialogBase);

            /// <summary>通用参数修改对话框</summary>
            public const string CommonChangeParamDialog = nameof(CommonChangeParamDialog);

            /// <summary>登录视图</summary>
            public const string LoginView = nameof(LoginView);

        }

        /// <summary>
        /// 跨页面跳转时的导航参数名
        /// </summary>
        public static class Parameters
        {
            /// <summary>打开日志查询页时传入一个时间（DateTime），页面直接显示它前后 1 分钟的日志</summary>
            public const string LogAroundTime = nameof(LogAroundTime);

            /// <summary>从哪个页面跳转过来（视图名），目标页据此提供返回按钮</summary>
            public const string ReturnView = nameof(ReturnView);
        }

        /// <summary>
        /// 区域导航常量
        /// </summary>
        public static class Regions
        {
            /// <summary>日志列表区域</summary>
            public const string LoggingListRegion = nameof(LoggingListRegion);

            /// <summary>软件视图区域</summary>
            public const string SoftwareViewRegion = nameof(SoftwareViewRegion);

            /// <summary>调试视图区域</summary>
            public const string DebugViewRegion = nameof(DebugViewRegion);

            /// <summary>模组内容区域</summary>
            public const string MechanismContentRegion = nameof(MechanismContentRegion);

            /// <summary>工站调试模块右侧内容区域</summary>
            public const string StationContentRegion = nameof(StationContentRegion);
            /// <summary>工站控制器内容区域</summary>
            public const string StationControllerContentRegion = nameof(StationControllerContentRegion);
            /// <summary>通讯调试模块右侧内容区域</summary>
            public const string CommunicationViewRegion = nameof(CommunicationViewRegion);
        }

        /// <summary>
        /// 视图导航常量
        /// </summary>
        public static class Views
        {
            #region 日志
            /// <summary>日志列表视图</summary>
            public const string LoggingListView = nameof(LoggingListView);

            /// <summary>日志管理视图</summary>
            public const string LogManagementView = nameof(LogManagementView);
            #endregion

            #region 参数管理
            /// <summary>参数视图</summary>
            public const string ParameterView = nameof(ParameterView);
            /// <summary>系统配置参数视图</summary>
            public const string ParameterView_SystemConfigParam = nameof(ParameterView_SystemConfigParam);
            /// <summary>通用参数视图</summary>
            public const string CommonParamView = nameof(CommonParamView);
            /// <summary>硬件参数视图</summary>
            public const string ParameterView_HardwareParam = nameof(ParameterView_HardwareParam);
            /// <summary>用户登录参数视图</summary>
            public const string ParameterView_UserLoginParam = nameof(ParameterView_UserLoginParam);
            #endregion

            #region 登录
            /// <summary>页面权限视图</summary>
            public const string PagePermissionView = nameof(PagePermissionView);

            /// <summary>用户管理视图</summary>
            public const string UserManagementView = nameof(UserManagementView);

            /// <summary>异常权限配置视图（按权限等级配置报警码的清除等级）</summary>
            public const string AlarmPermissionView = nameof(AlarmPermissionView);
            #endregion

            #region 调试
            /// <summary>SecsGem调试视图</summary>
            public const string SecsGemDebugView = nameof(SecsGemDebugView);
            /// <summary>硬件调试视图</summary>
            public const string HardwareDebugView = nameof(HardwareDebugView);
            /// <summary>模组调试视图</summary>
            public const string MechanismDebugView = nameof(MechanismDebugView);
            /// <summary>轴调试视图</summary>
            public const string AxisDebugView = nameof(AxisDebugView);
            /// <summary>IO调试视图</summary>
            public const string IODebugView = nameof(IODebugView);
            /// <summary>扫码枪调试视图</summary>
            public const string BarcodeScanDebugView = nameof(BarcodeScanDebugView);
            /// <summary>工站调试视图</summary>
            public const string StationDebugView = nameof(StationDebugView);

            /// <summary>运动控制卡调试视图</summary>
            public const string CardDebugView = nameof(CardDebugView);
            /// <summary>相机调试视图</summary>
            public const string CameraDebugView = nameof(CameraDebugView);
            /// <summary>光源控制器调试视图</summary>
            public const string LightControllerDebugView = nameof(LightControllerDebugView);
            /// <summary>线阵（线扫）相机调试视图</summary>
            public const string LineScanCameraDebugView = nameof(LineScanCameraDebugView);
            /// <summary>图像采集卡调试视图</summary>
            public const string FrameGrabberDebugView = nameof(FrameGrabberDebugView);
            /// <summary>辅助编码器调试视图</summary>
            public const string AuxEncoderDebugView = nameof(AuxEncoderDebugView);
            /// <summary>模拟量 IO 调试视图（AI 实时值 / AO 写出 / 仿真注入 / 通道配置）</summary>
            public const string AnalogIODebugView = nameof(AnalogIODebugView);
            /// <summary>网络摄像机调试视图（单台实例：只读参数 + 预览/抓图）</summary>
            public const string NetworkCameraDebugView = nameof(NetworkCameraDebugView);
            /// <summary>网络摄像机分组参数视图（组内全部摄像机的参数表单，可改、不自动重载）</summary>
            public const string NetworkCameraGroupView = nameof(NetworkCameraGroupView);

            /// <summary>通讯综合调试视图</summary>
            public const string CommunicationDebugView = nameof(CommunicationDebugView);
            /// <summary>TCP服务端调试视图</summary>
            public const string TcpServerDebugView = nameof(TcpServerDebugView);
            /// <summary>TCP客户端调试视图</summary>
            public const string TcpClientDebugView = nameof(TcpClientDebugView);
            /// <summary>文件传输通道调试视图</summary>
            public const string FileTransferDebugView = nameof(FileTransferDebugView);
            /// <summary>Modbus RTU 主站调试视图</summary>
            public const string ModbusRtuDebugView = nameof(ModbusRtuDebugView);
            /// <summary>Modbus TCP 主站调试视图</summary>
            public const string ModbusTcpDebugView = nameof(ModbusTcpDebugView);
            /// <summary>串口调试视图</summary>
            public const string SerialPortDebugView = nameof(SerialPortDebugView);

            /// <summary>语音播报调试视图（ISpeechService 的设置、试播、生成 WAV、播报记录）</summary>
            public const string SpeechDebugView = nameof(SpeechDebugView);

            /// <summary>资源与例程视图（受监控资源总览 + 例程运行观察）</summary>
            public const string ResourceRoutineDebugView = nameof(ResourceRoutineDebugView);

            #endregion

            #region 主界面
            /// <summary>主视图</summary>
            public const string MainView = nameof(MainView);

            /// <summary>首页视图</summary>
            public const string HomeView = nameof(HomeView);
            #endregion


            #region 生产数据
            /// <summary>生产监控视图</summary>
            public const string ProductionMonitorView = nameof(ProductionMonitorView);
            /// <summary>生产历史视图</summary>
            public const string ProductionHistoryView = nameof(ProductionHistoryView);
            #endregion


            #region 报警中心
            /// <summary>报警中心视图</summary>
            public const string AlarmCenterView = nameof(AlarmCenterView);
            #endregion
        }

    }
}
