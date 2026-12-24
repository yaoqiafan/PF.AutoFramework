using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace PF.UI.Infrastructure.Dialog
{
    /// <summary>
    /// InputDialogView.xaml 的交互逻辑
    /// </summary>
    public partial class InputDialogView : UserControl
    {
        /// <summary>
        /// InputDialogView 视图
        /// </summary>
        public InputDialogView()
        {
            InitializeComponent();
            // 打开就能直接输入；有默认文本时全选，方便整体替换
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            {
                InputBox.Focus();
                InputBox.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }
}
