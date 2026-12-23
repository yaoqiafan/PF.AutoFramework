using PF.Core.Attributes;
using PF.Core.Constants;
using System.ComponentModel.DataAnnotations.Schema;
using System.Windows.Controls;

namespace PF.Modules.Production.Views
{

    [ModuleNavigation(NavigationConstants.Views.ProductionHistoryView, "生产历史数据",
      GroupName = "历史表单", GroupOrder = 4, Order = 1,
      GroupIcon = "/PF.UI.Infrastructure;component/Images/MenuGroup/7.png", // 组别 PNG 图片
      Icon = "ChartBar")]
   
    public partial class ProductionHistoryView : UserControl
    {
        /// <summary>初始化生产历史视图</summary>
        public ProductionHistoryView()
        {
            InitializeComponent();
        }
    }
}
