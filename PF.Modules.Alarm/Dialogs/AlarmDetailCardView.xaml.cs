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
using PF.UI.Shared.Tools;

namespace PF.Modules.Alarm.Dialogs
{
    /// <summary>
    /// AlarmDetailCardView.xaml 的交互逻辑
    /// </summary>
    public partial class AlarmDetailCardView : UserControl
    {
        /// <summary>初始化报警详情卡片视图</summary>
        public AlarmDetailCardView()
        {
            InitializeComponent();
            // XAML 里是微浮雕排版；扁平风格换成另一份排版，数据、尺寸和配色共用
            if (ThemeManager.State.IsFlat) Content = new AlarmDetailFlatLayout();
            AlarmPalette.Attach(this);
        }
    }
}
