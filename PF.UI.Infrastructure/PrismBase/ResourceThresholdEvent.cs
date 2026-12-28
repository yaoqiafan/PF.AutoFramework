using PF.Core.Models;
using Prism.Events;

namespace PF.UI.Infrastructure.PrismBase
{
    /// <summary>
    /// 本机 CPU / 内存占用持续超限、以及恢复时各发布一次的 Prism 事件。阈值和持续时间在公共参数里设置。
    /// 在后台线程发布，订阅方要改界面时用 <see cref="ThreadOption.UIThread"/>。
    /// </summary>
    public class ResourceThresholdEvent : PubSubEvent<ResourceThresholdInfo>
    {
    }
}
