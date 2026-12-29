using PF.Core.Attributes;
using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Configuration;
using PF.Infrastructure.Persistence;
using PF.UI.Resources;
using PF.UI.Shared.Data;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PF.Application.Base.Configuration
{
    /// <summary>登录庆祝动画特效类型。</summary>
    public enum ConfettiEffectType
    {
        /// <summary>基础炮弹礼花。</summary>
        BasicCannon,
        /// <summary>随机方向礼花。</summary>
        RandomDirection,
        /// <summary>写实风格礼花。</summary>
        RealisticLook,
        /// <summary>烟花特效。</summary>
        Fireworks,
        /// <summary>星星特效。</summary>
        Stars,
        /// <summary>雪花特效。</summary>
        Snow,
        /// <summary>彩带特效。</summary>
        SchoolPride,
    }

    /// <summary>
    /// 系统公共参数设置（JSON 文件存储，支持 PropertyGrid 展示）
    /// </summary>
    public class CommonSettings : IOperationLogSettings
    {
        /// <summary>公司名称（中文，显示在主界面标题栏）。</summary>
        [CategoryAttribute("A.基本信息")]
        [DisplayNameAttribute("1.公司名称")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public string COName { get; set; } = "聚力";

        /// <summary>公司名称（英文）。</summary>
        [CategoryAttribute("A.基本信息")]
        [DisplayNameAttribute("2.公司名称(英文)")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public string COName_EN { get; set; } = "PowerFocus";

        /// <summary>软件名称（中文，显示在主界面标题栏）。</summary>
        [CategoryAttribute("A.基本信息")]
        [DisplayNameAttribute("3.软件名称")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public string SoftWareName { get; set; } = "聚力智能标准软件框架";

        /// <summary>软件名称（英文）。</summary>
        [CategoryAttribute("A.基本信息")]
        [DisplayNameAttribute("4.软件名称(英文)")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public string SoftWareName_EN { get; set; } = "PowerFocus Standard Software Framework";

        /// <summary>软件主题（Dark / Light）。</summary>
        [CategoryAttribute("B.界面外观")]
        [DisplayNameAttribute("1.软件主题")]
        [BrowsableAttribute(true)]
        public SkinType Skin { get; set; } = SkinType.Dark;

        /// <summary>界面风格（微浮雕 / 扁平），与深浅主题互相独立。保存后立即切换；老配置文件里没有这一项时为微浮雕。</summary>
        [CategoryAttribute("B.界面外观")]
        [DisplayNameAttribute("2.界面风格")]
        [BrowsableAttribute(true)]
        [Editor(typeof(UIStylePropertyEditor), typeof(UIStylePropertyEditor))]
        public UIStyle UIStyle { get; set; } = UIStyle.Emboss;

        /// <summary>
        /// 品牌主色，<c>#RRGGBB</c>；留空为默认的绿色。按钮、选中、焦点、进度条等跟随，成功 / 警告 / 危险 / 信息的颜色不变。
        /// 保存后立即切换。界面上只列预设颜色，其他颜色可直接改 user.config。
        /// </summary>
        [CategoryAttribute("B.界面外观")]
        [DisplayNameAttribute("3.品牌主色")]
        [BrowsableAttribute(true)]
        [Editor(typeof(AccentColorPropertyEditor), typeof(AccentColorPropertyEditor))]
        public string AccentColor { get; set; } = string.Empty;

        /// <summary>界面密度：控件高度、表格行高、勾选框大小。保存后立即切换；页面里写死高度的控件不跟随。</summary>
        [CategoryAttribute("B.界面外观")]
        [DisplayNameAttribute("4.界面密度")]
        [BrowsableAttribute(true)]
        [Editor(typeof(UIDensityPropertyEditor), typeof(UIDensityPropertyEditor))]
        public UIDensity UIDensity { get; set; } = UIDensity.Standard;

        /// <summary>开机时自动启动软件。</summary>
        [CategoryAttribute("C.运行与权限")]
        [DisplayNameAttribute("1.开机自启动")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool AutoStart { get; set; } = false;

        /// <summary>无操作自动降权倒计时（秒）。保存后立即生效；小于 10 按 10 秒处理。</summary>
        [CategoryAttribute("C.运行与权限")]
        [DisplayNameAttribute("2.无操作自动降权时间(秒)")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public double NoUseTime { get; set; } = 60.0;

        /// <summary>
        /// 是否记录详细界面操作日志（ViewModelBase.SetLoggedProperty / LoggedCommand 选择性埋点）。
        /// 关闭后所有选择性操作日志埋点直接跳过，不产生反射与日志开销。
        /// </summary>
        [CategoryAttribute("D.日志")]
        [DisplayNameAttribute("1.启用详细操作日志")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableOperationLog { get; set; } = true;

        /// <summary>
        /// 主界面底部日志是否显示调试（Debug）信息。保存后对新产生的日志生效；关闭时调试信息仍写入日志文件，可在日志查询页查看。
        /// </summary>
        [CategoryAttribute("D.日志")]
        [DisplayNameAttribute("2.底部日志显示调试信息")]
        [BrowsableAttribute(true)]
        public bool ShowDebugLog { get; set; } = false;

        /// <summary>主窗口导航栏底部是否显示本机 CPU / 内存 / 磁盘占用。</summary>
        [CategoryAttribute("E.资源监控")]
        [DisplayNameAttribute("1.显示资源占用")]
        [BrowsableAttribute(true)]
        public bool ShowResourceUsage { get; set; } = true;

        /// <summary>
        /// 整机 CPU / 内存占用持续超过阈值时，写日志并发布 <see cref="PF.UI.Infrastructure.PrismBase.ResourceThresholdEvent"/>。
        /// 与是否显示资源占用无关；本组参数修改后立即生效。
        /// </summary>
        [CategoryAttribute("E.资源监控")]
        [DisplayNameAttribute("2.启用资源超限监控")]
        [BrowsableAttribute(true)]
        public bool EnableResourceThreshold { get; set; } = true;

        /// <summary>整机 CPU 占用阈值（%，按近 10 秒平均值判断）。低于阈值 5% 以上才算恢复。</summary>
        [CategoryAttribute("E.资源监控")]
        [DisplayNameAttribute("3.CPU超限阈值(%)")]
        [BrowsableAttribute(true)]
        public int CpuThreshold { get; set; } = 90;

        /// <summary>整机内存占用阈值（%）。低于阈值 5% 以上才算恢复。</summary>
        [CategoryAttribute("E.资源监控")]
        [DisplayNameAttribute("4.内存超限阈值(%)")]
        [BrowsableAttribute(true)]
        public int MemoryThreshold { get; set; } = 90;

        /// <summary>占用连续超过阈值多少秒才算超限。</summary>
        [CategoryAttribute("E.资源监控")]
        [DisplayNameAttribute("5.超限持续时间(秒)")]
        [BrowsableAttribute(true)]
        public int ResourceThresholdSeconds { get; set; } = 30;

        /// <summary>资源超限时是否同时产生警告级报警（不停机，恢复后自动清除）。</summary>
        [CategoryAttribute("E.资源监控")]
        [DisplayNameAttribute("6.资源超限时报警")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableResourceAlarm { get; set; } = false;

        /// <summary>操作员登录时是否播放庆祝动画。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("1.启用操作员登录动画")]
        [BrowsableAttribute(true)]
        public bool EnableOperatorAnimation { get; set; } = false;

        /// <summary>操作员登录庆祝动画类型。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("2.操作员动画样式")]
        [BrowsableAttribute(true)]
        public ConfettiEffectType OperatorAnimationType { get; set; } = ConfettiEffectType.SchoolPride;

        /// <summary>工程师登录时是否播放庆祝动画。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("3.启用工程师登录动画")]
        [BrowsableAttribute(true)]
        public bool EnableEngineerAnimation { get; set; } = false;

        /// <summary>工程师登录庆祝动画类型。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("4.工程师动画样式")]
        [BrowsableAttribute(true)]
        public ConfettiEffectType EngineerAnimationType { get; set; } = ConfettiEffectType.RealisticLook;

        /// <summary>管理员登录时是否播放庆祝动画。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("5.启用管理员登录动画")]
        [BrowsableAttribute(true)]
        public bool EnableAdministratorAnimation { get; set; } = false;

        /// <summary>管理员登录庆祝动画类型。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("6.管理员动画样式")]
        [BrowsableAttribute(true)]
        public ConfettiEffectType AdministratorAnimationType { get; set; } = ConfettiEffectType.Fireworks;

        /// <summary>超级用户登录时是否播放庆祝动画。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("7.启用超级用户登录动画")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableSuperuserAnimation { get; set; } = true;

        /// <summary>超级用户登录庆祝动画类型。</summary>
        [CategoryAttribute("F.登录动画")]
        [DisplayNameAttribute("8.超级用户动画样式")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public ConfettiEffectType SuperuserAnimationType { get; set; } = ConfettiEffectType.Stars;

        /// <summary>启动屏窗口样式。下次启动生效。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("01.窗口样式")]
        [BrowsableAttribute(true)]
        [Editor(typeof(SplashWindowModePropertyEditor), typeof(SplashWindowModePropertyEditor))]
        [RequiredLevel(UserLevel.SuperUser)]
        public SplashWindowMode SplashWindowMode { get; set; } = SplashWindowMode.Auto;

        /// <summary>半透明磨砂 / 壁纸底色样式下，主题底色的浓度（0～1，越大越不透）。其余样式不用。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("02.背景浓度(0~1)")]
        [BrowsableAttribute(true)]
        [Editor(typeof(RatioPropertyEditor), typeof(RatioPropertyEditor))]
        [RequiredLevel(UserLevel.SuperUser)]
        public double SplashMaterialOpacity { get; set; } = 0.1;

        /// <summary>浅色主题下的启动屏 LOGO 图片路径，可填绝对路径或相对程序目录的路径；留空用默认 LOGO。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("03.浅色LOGO路径(空为默认)")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public string SplashLogoPath { get; set; } = string.Empty;

        /// <summary>深色主题下的启动屏 LOGO 图片路径；留空沿用浅色 LOGO，两项都空时用默认 LOGO（深色主题自动显示亮绿色）。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("04.深色LOGO路径(空为同浅色)")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public string SplashDarkLogoPath { get; set; } = string.Empty;

        /// <summary>是否启用加载界面详细日志</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("05.启用加载界面详细日志")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableDetailedLog { get; set; } = true;

        /// <summary>启动屏入场动画（卡片放大淡入、文字依次上浮）。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("06.启用入场动画")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableSplashEntranceAnimation { get; set; } = true;

        /// <summary>启动屏 LOGO 扫光。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("07.启用LOGO扫光")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableSplashLogoShine { get; set; } = true;

        /// <summary>启动屏背景流光（软件渲染、远程桌面下不显示）。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("08.启用背景流光")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableSplashAmbientGlow { get; set; } = true;

        /// <summary>启动屏状态文字与进度的过渡动画。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("09.启用状态过渡动画")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableSplashStatusTransition { get; set; } = true;

        /// <summary>启动屏退场动画（关闭前约 0.3 秒淡出）。</summary>
        [CategoryAttribute("G.启动屏")]
        [DisplayNameAttribute("10.启用退场动画")]
        [BrowsableAttribute(true)]
        [RequiredLevel(UserLevel.SuperUser)]
        public bool EnableSplashExitAnimation { get; set; } = true;

        /// <summary>user.config 文件完整路径。</summary>
        [Browsable(false)]
        [JsonIgnore]
        public static string ConfigFilePath => Path.Combine(ConstGlobalParam.ConfigPath, "user.config");

        /// <summary>最近一次 <see cref="Save"/> 失败的原因；成功时为 null。</summary>
        [Browsable(false)]
        [JsonIgnore]
        public string? LastSaveError { get; private set; }

        /// <summary>保存成功后触发，供需要立即生效的功能刷新（在调用 <see cref="Save"/> 的线程上）。</summary>
        public event EventHandler? Saved;

        /// <summary>
        /// 将当前配置序列化为 JSON 并原子写入 <see cref="ConfigFilePath"/>。返回是否成功，失败原因见 <see cref="LastSaveError"/>。
        /// <para>原子写入：此前直接覆盖，断电时文件只写一半，下次启动解析失败按默认值运行，再一保存原配置就没了。</para>
        /// </summary>
        public bool Save()
        {
            try
            {
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                AtomicFile.WriteAllText(ConfigFilePath, json);
                LastSaveError = null;
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
                return false;
            }

            Saved?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>
        /// 从 <see cref="ConfigFilePath"/> 读取 JSON 并反序列化；文件不存在或损坏时返回默认实例。
        /// 损坏的文件先另存为 <c>user.config.corrupt-时间戳</c>，避免随后的保存把它覆盖掉后无从恢复。
        /// </summary>
        public static CommonSettings Load()
        {
            if (File.Exists(ConfigFilePath))
            {
                try
                {
                    string json = File.ReadAllText(ConfigFilePath);
                    return JsonSerializer.Deserialize<CommonSettings>(json) ?? new CommonSettings();
                }
                catch
                {
                    AtomicFile.BackupCorrupt(ConfigFilePath);
                    return new CommonSettings();
                }
            }
            return new CommonSettings();
        }
    }
}
