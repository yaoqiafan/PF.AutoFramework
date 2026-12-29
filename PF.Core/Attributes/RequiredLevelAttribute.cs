using PF.Core.Enums;

namespace PF.Core.Attributes
{
    /// <summary>
    /// 参数项的最低可见等级：当前用户低于该等级时，属性面板不显示这一项。没标的属性不受限制。
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class RequiredLevelAttribute : Attribute
    {
        /// <summary>指定最低可见等级</summary>
        public RequiredLevelAttribute(UserLevel level) => Level = level;

        /// <summary>最低可见等级</summary>
        public UserLevel Level { get; }
    }
}
