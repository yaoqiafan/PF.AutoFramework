using PF.UI.Infrastructure.PrismBase;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace PF.UI.Infrastructure.Dialog.ViewModels
{
    /// <summary>
    /// PFDialogViewModelBase 视图模型
    /// </summary>
    public class MessageDialogViewModel : PFDialogViewModelBase
    {
        private string _message;
        /// <summary>
        /// Message
        /// </summary>
        public string Message
        {
            get => _message;
            set => SetProperty(ref _message, value);
        }

        private string _iconText;
        /// <summary>
        /// IconText 上下文
        /// </summary>
        public string IconText
        {
            get => _iconText;
            set => SetProperty(ref _iconText, value);
        }

        private string _iconColor = "#333333";
        /// <summary>
        /// IconColor
        /// </summary>
        public string IconColor
        {
            get => _iconColor;
            set => SetProperty(ref _iconColor, value);
        }

        private MessageBoxImage _image;
        /// <summary>弹窗类型，决定图标和颜色</summary>
        public MessageBoxImage Image
        {
            get => _image;
            set => SetProperty(ref _image, value);
        }

        private bool _isOkOnly;
        /// <summary>只有「确定」一个按钮：回车 / Esc 可关闭</summary>
        public bool IsOkOnly
        {
            get => _isOkOnly;
            set => SetProperty(ref _isOkOnly, value);
        }

        private bool _isCancelable;
        /// <summary>有「取消」按钮：Esc 等同取消</summary>
        public bool IsCancelable
        {
            get => _isCancelable;
            set => SetProperty(ref _isCancelable, value);
        }

        /// <inheritdoc />
        public override bool CanResize => false;

        // 控制按钮显示的属性
        private Visibility _okVisibility = Visibility.Collapsed;
        /// <summary>
        /// OkVisibility
        /// </summary>
        public Visibility OkVisibility
        {
            get => _okVisibility;
            set => SetProperty(ref _okVisibility, value);
        }

        private Visibility _cancelVisibility = Visibility.Collapsed;
        /// <summary>
        /// CancelVisibility
        /// </summary>
        public Visibility CancelVisibility
        {
            get => _cancelVisibility;
            set => SetProperty(ref _cancelVisibility, value);
        }

        private Visibility _yesVisibility = Visibility.Collapsed;
        /// <summary>
        /// YesVisibility
        /// </summary>
        public Visibility YesVisibility
        {
            get => _yesVisibility;
            set => SetProperty(ref _yesVisibility, value);
        }

        private Visibility _noVisibility = Visibility.Collapsed;
        /// <summary>
        /// NoVisibility
        /// </summary>
        public Visibility NoVisibility
        {
            get => _noVisibility;
            set => SetProperty(ref _noVisibility, value);
        }

        // 命令
        /// <summary>
        /// CloseDialogCommand
        /// </summary>
        public DelegateCommand<string> CloseDialogCommand { get; }

        /// <summary>
        /// MessageDialogViewModel 视图模型
        /// </summary>
        public MessageDialogViewModel()
        {
            CloseDialogCommand = new DelegateCommand<string>(ExecuteCloseDialog);
        }

        private void ExecuteCloseDialog(string parameter)
        {
            ButtonResult result = ButtonResult.None;
            string actionText = parameter?.ToLower() switch
            {
                "ok"     => "确定",
                "cancel" => "取消",
                "yes"    => "是",
                "no"     => "否",
                _        => parameter ?? "未知"
            };
            switch (parameter?.ToLower())
            {
                case "ok": result = ButtonResult.OK; break;
                case "cancel": result = ButtonResult.Cancel; break;
                case "yes": result = ButtonResult.Yes; break;
                case "no": result = ButtonResult.No; break;
            }
            LogService.Info($"[消息弹窗] 用户[{CurrentUserName}] 点击「{actionText}」 | 标题：{Title} | 内容：{Message}", "操作日志");
            RequestClose.Invoke(new DialogResult(result));
        }

        /// <summary>
        /// 处理DialogOpened事件
        /// </summary>
        public override void OnDialogOpened(IDialogParameters parameters)
        {
            base.OnDialogOpened(parameters);

            Message = parameters.GetValue<string>("Message") ?? "";
            Title = parameters.GetValue<string>("Title") ?? "提示";

            var buttons = parameters.GetValue<MessageBoxButton>("Buttons");
            var image = parameters.GetValue<MessageBoxImage>("Image");

            ConfigureButtons(buttons);
            ConfigureIcon(image);
            Image = image;
            IsOkOnly = buttons == MessageBoxButton.OK;
            IsCancelable = buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel;
        }

        private void ConfigureButtons(MessageBoxButton buttons)
        {
            OkVisibility = CancelVisibility = YesVisibility = NoVisibility = Visibility.Collapsed;

            switch (buttons)
            {
                case MessageBoxButton.OK:
                    OkVisibility = Visibility.Visible;
                    break;
                case MessageBoxButton.OKCancel:
                    OkVisibility = CancelVisibility = Visibility.Visible;
                    break;
                case MessageBoxButton.YesNo:
                    YesVisibility = NoVisibility = Visibility.Visible;
                    break;
                case MessageBoxButton.YesNoCancel:
                    YesVisibility = NoVisibility = CancelVisibility = Visibility.Visible;
                    break;
            }
        }

        private void ConfigureIcon(MessageBoxImage image)
        {
            switch (image)
            {
                case MessageBoxImage.Information:
                    IconText = "ℹ️"; IconColor = "#2196F3"; break; // Info blue
                case MessageBoxImage.Warning:
                    IconText = "⚠️"; IconColor = "#FF9800"; break; // Warning orange
                case MessageBoxImage.Error:
                    IconText = "❌"; IconColor = "#F44336"; break; // Error red
                case MessageBoxImage.Question:
                    IconText = "❓"; IconColor = "#4CAF50"; break; // Question green
                default:
                    IconText = ""; break;
            }
        }
    }
}
