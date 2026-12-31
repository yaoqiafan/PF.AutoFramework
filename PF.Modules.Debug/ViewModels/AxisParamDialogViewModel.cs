using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.UI.Infrastructure.PrismBase;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>轴参数对话框 ViewModel</summary>
    public class AxisParamDialogViewModel : PFDialogViewModelBase
    {
        /// <inheritdoc />
        public override bool CanResize => false;

        /// <summary>初始化轴参数对话框 ViewModel</summary>
        public AxisParamDialogViewModel()
        {
            Title = "轴参数更改";

            ConfirmCommand = new DelegateCommand(ONParamConfirmed);

            CancelCommand = new DelegateCommand(() =>
            {
                LogService.Info($"[轴参数] 用户[{CurrentUserName}] 取消修改轴参数", "操作日志");
                RequestClose.Invoke(new DialogResult()
                {
                    Result = ButtonResult.Cancel,
                });
            });
        }

        // 打开时的减速比，确认时用来判断是否改过
        private double _originalGearRatio = 1;

        private AxisParamViewModel _ParamInstence;

        /// <summary>获取或设置轴参数实例</summary>
        public AxisParamViewModel ParamInstence // 提示：Instence 可能是拼写错误，建议改为 Instance
        {
            get { return _ParamInstence; }
            set { SetProperty(ref _ParamInstence, value); }
        }

        #region 接口实现

        /// <summary>对话框打开时加载轴参数</summary>
        public override void OnDialogOpened(IDialogParameters parameters)
        {
            base.OnDialogOpened(parameters);
            if (parameters.ContainsKey("Data"))
            {
                var paramItem = parameters.GetValue<AxisParam>("Data");
                ParamInstence = paramItem.ToViewModel();
                _originalGearRatio = paramItem?.GearRatio ?? 1;
            }
        }

        private void ONParamConfirmed()
        {
            if (ParamInstence == null)
                return;

            var errors = Validate(ParamInstence);
            if (errors.Count > 0)
            {
                MessageService.ShowMessage("参数未保存，请先修改：\n" + string.Join("\n", errors.Select(e => "· " + e)),
                    "轴参数", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 减速比决定位置和速度的换算：改了以后，原来示教的点位对应的实际位置就变了
            if (ParamInstence.GearRatio != _originalGearRatio)
            {
                bool confirmed = false;
                MessageService.ShowMessage(
                    $"减速比将从 {_originalGearRatio} 改为 {ParamInstence.GearRatio}，保存后立即生效。\n\n" +
                    "原有点位、软限位和速度对应的实际位置与快慢都会变化。\n保存后请先重新回零，并低速核对所有点位，再运行设备。\n\n确定保存吗？",
                    "减速比已修改", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    result => confirmed = result == ButtonResult.Yes);
                if (!confirmed) return;
            }

            LogService.Info(
                $"[轴参数] 用户[{CurrentUserName}] 确认修改轴参数 | " +
                $"速度:{ParamInstence.Vel} 加速度:{ParamInstence.Acc} 减速度:{ParamInstence.Dec} " +
                $"定位精度:{ParamInstence.PositioningAccuracy} 回零速度:{ParamInstence.HomeVel} 回零低速倍率:{ParamInstence.HomeLowVelRatio} 减速比:{_originalGearRatio}→{ParamInstence.GearRatio} " +
                $"回零模式:{ParamInstence.HomeModel} 回零加速度:{ParamInstence.HomeAcc} 回零减速度:{ParamInstence.HomeDec} 回零偏移:{ParamInstence.HomeOffset} " +
                $"软限位:{(ParamInstence.LimitVisEnable ? $"启用 [{ParamInstence.LimitMel}, {ParamInstence.LimitPel}]" : "不启用")}",
                "操作日志");

            DialogParameters paras = new DialogParameters();
            paras.Add("CallBackParamItem", ParamInstence.ToModel());

            RequestClose.Invoke(new DialogResult()
            {
                Result = ButtonResult.Yes,
                Parameters = paras
            });
        }

        /// <summary>检查参数，返回全部问题。速度类允许为 0（有的轴只用点表里的速度），真机用到 0 时会拒绝运动。</summary>
        private static List<string> Validate(AxisParamViewModel p)
        {
            var errors = new List<string>();
            if (!(p.GearRatio > 0) || !double.IsFinite(p.GearRatio)) errors.Add($"减速比 {p.GearRatio} 无效，需大于 0（直连填 1）");
            if (!(p.HomeLowVelRatio >= 1) || !double.IsFinite(p.HomeLowVelRatio)) errors.Add($"回零低速倍率 {p.HomeLowVelRatio} 无效，不能小于 1");
            foreach (var (name, value) in new[]
                     {
                         ("运行速度", p.Vel), ("运行加速度", p.Acc), ("运行减速度", p.Dec), ("定位精度", p.PositioningAccuracy),
                         ("回零速度", p.HomeVel), ("回零加速度", p.HomeAcc), ("回零减速度", p.HomeDec),
                     })
            {
                if (!(value >= 0) || !double.IsFinite(value)) errors.Add($"{name} {value} 无效，不能是负数");
            }
            if (!double.IsFinite(p.HomeOffset)) errors.Add($"回零偏移 {p.HomeOffset} 无效");
            if (p.HomeModel is < 0 or > ushort.MaxValue) errors.Add($"回零模式 {p.HomeModel} 无效，应为 0～{ushort.MaxValue}");
            if (p.LimitVisEnable && !(double.IsFinite(p.LimitPel) && double.IsFinite(p.LimitMel) && p.LimitPel > p.LimitMel))
                errors.Add($"启用软限位时，正极限（{p.LimitPel}）必须大于负极限（{p.LimitMel}）");
            return errors;
        }

        #endregion
    }

    /// <summary>
    /// 轴参数实体与 ViewModel 转换扩展方法
    /// </summary>
    public static class AxisParamExtensions
    {
        /// <summary>
        /// 将 Model (AxisParam) 转换为 ViewModel (AxisParamViewModel)
        /// </summary>
        public static AxisParamViewModel ToViewModel(this AxisParam model)
        {
            if (model == null) return null;

            return new AxisParamViewModel
            {
                Vel = model.Vel,
                Acc = model.Acc,
                Dec = model.Dec,
                PelVisEnabled = model.PelVisEnabled,
                MelVisEnabled = model.MelVisEnabled,
                ORGVisEnabled = model.ORGVisEnabled,
                HomeModel = model.HomeModel,
                HomeVel = model.HomeVel,
                HomeLowVelRatio = model.HomeLowVelRatio,
                HomeAcc = model.HomeAcc,
                HomeDec = model.HomeDec,
                HomeOffset = model.HomeOffset,
                HomeModelFixed = model.HomeModelFixed,
                PelHomeModel = model.PelHomeModel,
                MelHomeModel = model.MelHomeModel,
                LimitVisEnable = model.LimitVisEnable,
                LimitPel = model.LimitPel,
                LimitMel = model.LimitMel,
                PositioningAccuracy = model.PositioningAccuracy,
                GearRatio = model.GearRatio,
            };
        }

        /// <summary>
        /// 将 ViewModel (AxisParamViewModel) 转换为 Model (AxisParam)
        /// </summary>
        public static AxisParam ToModel(this AxisParamViewModel viewModel)
        {
            if (viewModel == null) return null;

            return new AxisParam
            {
                Vel = viewModel.Vel,
                Acc = viewModel.Acc,
                Dec = viewModel.Dec,
                PelVisEnabled = viewModel.PelVisEnabled,
                MelVisEnabled = viewModel.MelVisEnabled,
                ORGVisEnabled = viewModel.ORGVisEnabled,
                HomeModel = viewModel.HomeModel,
                HomeVel = viewModel.HomeVel,
                HomeLowVelRatio = viewModel.HomeLowVelRatio,
                HomeAcc = viewModel.HomeAcc,
                HomeDec = viewModel.HomeDec,
                HomeOffset = viewModel.HomeOffset,
                HomeModelFixed = viewModel.HomeModelFixed,
                PelHomeModel = viewModel.PelHomeModel,
                MelHomeModel = viewModel.MelHomeModel,
                LimitVisEnable = viewModel.LimitVisEnable,
                LimitPel = viewModel.LimitPel,
                LimitMel = viewModel.LimitMel,
                PositioningAccuracy = viewModel.PositioningAccuracy,
                GearRatio = viewModel.GearRatio,
            };
        }
    }

    /// <summary>
    /// 轴参数信息 ViewModel
    /// </summary>
    public class AxisParamViewModel : BindableBase
    {
        #region 基本运行参数

        private double _vel;
        /// <summary>获取或设置运行速度</summary>
        [CategoryAttribute("A. 基本运行参数")]
        [DisplayNameAttribute("1.运行速度")]
        [BrowsableAttribute(true)]
        public double Vel
        {
            get { return _vel; }
            set { SetProperty(ref _vel, value); }
        }

        private double _acc;
        /// <summary>获取或设置运行加速度</summary>
        [CategoryAttribute("A. 基本运行参数")]
        [DisplayNameAttribute("2.运行加速度")]
        [BrowsableAttribute(true)]
        public double Acc
        {
            get { return _acc; }
            set { SetProperty(ref _acc, value); }
        }

        private double _dec;
        /// <summary>获取或设置运行减速度</summary>
        [CategoryAttribute("A. 基本运行参数")]
        [DisplayNameAttribute("3.运行减速度")]
        [BrowsableAttribute(true)]
        public double Dec
        {
            get { return _dec; }
            set { SetProperty(ref _dec, value); }
        }

        private double _positioningAccuracy;
        /// <summary>获取或设置定位精度</summary>
        [CategoryAttribute("A. 基本运行参数")]
        [DisplayNameAttribute("4.定位精度")]
        [DescriptionAttribute("运动停下后允许的位置偏差，单位与点位相同；判断是否在某个点位时也用它。填 0 时按点表总行程的 1% 粗略核对，关键轴请填写。")]
        [BrowsableAttribute(true)]
        public double PositioningAccuracy
        {
            get { return _positioningAccuracy; }
            set { SetProperty(ref _positioningAccuracy, value); }
        }

        private double _gearRatio = 1;
        /// <summary>获取或设置减速比</summary>
        [CategoryAttribute("A. 基本运行参数")]
        [DisplayNameAttribute("5.减速比")]
        [DescriptionAttribute("电机侧 → 负载侧的传动比（电机转 N 圈、负载侧转 1 圈时为 N），默认 1（直连，不换算）。不为 1 时，轴的位置 / 速度 / 加减速按负载侧单位：下发板卡前乘以本值，读回位置除以本值。板卡的脉冲当量须按电机侧配置；已按负载侧配好的轴保持 1。")]
        [BrowsableAttribute(true)]
        public double GearRatio
        {
            get { return _gearRatio; }
            set { SetProperty(ref _gearRatio, value); }
        }

        #endregion

        #region 限位与极限参数

        private bool _pelVisEnabled;
        /// <summary>获取或设置正极限硬限位启用</summary>
        [CategoryAttribute("B. 限位与极限参数")]
        [DisplayNameAttribute("正极限硬限位启用")]
        [BrowsableAttribute(false)] // 目前没有实际作用，不显示；已保存的值保留
        public bool PelVisEnabled
        {
            get { return _pelVisEnabled; }
            set { SetProperty(ref _pelVisEnabled, value); }
        }

        private bool _melVisEnabled;
        /// <summary>获取或设置负极限硬限位启用</summary>
        [CategoryAttribute("B. 限位与极限参数")]
        [DisplayNameAttribute("负极限硬限位启用")]
        [BrowsableAttribute(false)] // 目前没有实际作用，不显示；已保存的值保留
        public bool MelVisEnabled
        {
            get { return _melVisEnabled; }
            set { SetProperty(ref _melVisEnabled, value); }
        }

        private bool _orgVisEnabled;
        /// <summary>获取或设置原点限位启用</summary>
        [CategoryAttribute("B. 限位与极限参数")]
        [DisplayNameAttribute("原点限位启用")]
        [BrowsableAttribute(false)] // 目前没有实际作用，不显示；已保存的值保留
        public bool ORGVisEnabled
        {
            get { return _orgVisEnabled; }
            set { SetProperty(ref _orgVisEnabled, value); }
        }

        private bool _limitVisEnable;
        /// <summary>获取或设置软限位启用</summary>
        [CategoryAttribute("B. 限位与极限参数")]
        [DisplayNameAttribute("1.软限位启用")]
        [DescriptionAttribute("默认不启用，不启用时完全不检查。启用后，目标超出范围的运动会被拒绝；点动途中越界不会自动停。位置以回零后的坐标为准。")]
        [BrowsableAttribute(true)]
        public bool LimitVisEnable
        {
            get { return _limitVisEnable; }
            set { SetProperty(ref _limitVisEnable, value); }
        }

        private double _limitPel;
        /// <summary>获取或设置正极限软限位</summary>
        [CategoryAttribute("B. 限位与极限参数")]
        [DisplayNameAttribute("2.正极限软限位")]
        [BrowsableAttribute(true)]
        public double LimitPel
        {
            get { return _limitPel; }
            set { SetProperty(ref _limitPel, value); }
        }

        private double _limitMel;
        /// <summary>获取或设置负极限软限位</summary>
        [CategoryAttribute("B. 限位与极限参数")]
        [DisplayNameAttribute("3.负极限软限位")]
        [BrowsableAttribute(true)]
        public double LimitMel
        {
            get { return _limitMel; }
            set { SetProperty(ref _limitMel, value); }
        }

        #endregion

        #region 回零参数

        private int _homeModel;
        /// <summary>获取或设置回零模式</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("1.回零模式")]
        [BrowsableAttribute(true)]
        public int HomeModel
        {
            get { return _homeModel; }
            set { SetProperty(ref _homeModel, value); }
        }

        private bool _homeModelFixed;
        /// <summary>获取或设置回零模式固定标志</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("回零模式固定标志")]
        [BrowsableAttribute(false)] // 目前没有实际作用，不显示；已保存的值保留
        public bool HomeModelFixed
        {
            get { return _homeModelFixed; }
            set { SetProperty(ref _homeModelFixed, value); }
        }

        private int _pelHomeModel;
        /// <summary>获取或设置正极限回零模式</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("正极限回零模式")]
        [BrowsableAttribute(false)] // 目前没有实际作用，不显示；已保存的值保留
        public int PelHomeModel
        {
            get { return _pelHomeModel; }
            set { SetProperty(ref _pelHomeModel, value); }
        }

        private int _melHomeModel;
        /// <summary>获取或设置负极限回零模式</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("负极限回零模式")]
        [BrowsableAttribute(false)] // 目前没有实际作用，不显示；已保存的值保留
        public int MelHomeModel
        {
            get { return _melHomeModel; }
            set { SetProperty(ref _melHomeModel, value); }
        }

        private double _homeVel;
        /// <summary>获取或设置回零速度</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("2.回零速度")]
        [BrowsableAttribute(true)]
        public double HomeVel
        {
            get { return _homeVel; }
            set { SetProperty(ref _homeVel, value); }
        }

        private double _homeLowVelRatio = 10;
        /// <summary>获取或设置回零低速倍率（除数）</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("3.回零低速倍率")]
        [DescriptionAttribute("回零低速 = 回零速度 ÷ 本值，默认 10。低速用于回零第二段（反向慢速寻原点 / 寻 Z 相）；不能小于 1。")]
        [BrowsableAttribute(true)]
        public double HomeLowVelRatio
        {
            get { return _homeLowVelRatio; }
            set { SetProperty(ref _homeLowVelRatio, value); }
        }

        private double _homeAcc;
        /// <summary>获取或设置回零加速度</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("4.回零加速度")]
        [BrowsableAttribute(true)]
        public double HomeAcc
        {
            get { return _homeAcc; }
            set { SetProperty(ref _homeAcc, value); }
        }

        private double _homeDec;
        /// <summary>获取或设置回零减速度</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("5.回零减速度")]
        [BrowsableAttribute(true)]
        public double HomeDec
        {
            get { return _homeDec; }
            set { SetProperty(ref _homeDec, value); }
        }

        private double _homeOffest;
        /// <summary>获取或设置回零偏移</summary>
        [CategoryAttribute("C. 回零参数")]
        [DisplayNameAttribute("6.回零偏移")]
        [BrowsableAttribute(true)]
        public double HomeOffset
        {
            get { return _homeOffest; }
            set { SetProperty(ref _homeOffest, value); }
        }

        #endregion
    }
}