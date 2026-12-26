using PF.UI.Controls;
using PF.UI.Shared.Data;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace PF.Modules.Parameter.Dialog.Editors
{
    /// <summary>扫码异常图保存方式的下拉编辑器：显示中文说明，存的是 Off / Selected / All，空串表示按程序默认。</summary>
    public class BarcodeImageSaveModePropertyEditor : PropertyEditorBase
    {
        private static readonly KeyValuePair<string, string>[] Options =
        [
            new(string.Empty, "按程序默认"),
            new("Off", "关闭"),
            new("Selected", "仅采用帧"),
            new("All", "全部帧"),
        ];

        /// <inheritdoc/>
        public override FrameworkElement CreateElement(PropertyItem propertyItem) => new System.Windows.Controls.ComboBox
        {
            IsEnabled = !propertyItem.IsReadOnly,
            ItemsSource = Options,
            SelectedValuePath = "Key",
            DisplayMemberPath = "Value"
        };

        /// <inheritdoc/>
        public override DependencyProperty GetDependencyProperty() => Selector.SelectedValueProperty;
    }
}