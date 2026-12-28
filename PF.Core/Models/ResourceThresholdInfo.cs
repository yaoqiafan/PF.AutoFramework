using System;

namespace PF.Core.Models
{
    /// <summary>参与超限判断的本机资源。</summary>
    public enum SystemResourceKind
    {
        /// <summary>CPU。</summary>
        Cpu,
        /// <summary>物理内存。</summary>
        Memory
    }

    /// <summary>本机 CPU / 内存占用超限或恢复的信息。</summary>
    /// <param name="Kind">哪一项资源。</param>
    /// <param name="IsExceeded">true 为持续超限，false 为已恢复。</param>
    /// <param name="Percent">当时的整机占用率（0～100），CPU 为近 10 秒平均值。</param>
    /// <param name="Threshold">当时的阈值（%）。</param>
    /// <param name="OwnUsage">本程序自己的占用，如 "12.3%"、"1.25 GB"，用来区分是本程序还是其他软件占用高。</param>
    /// <param name="Time">发生时间。</param>
    public sealed record ResourceThresholdInfo(
        SystemResourceKind Kind, bool IsExceeded, double Percent, double Threshold, string OwnUsage, DateTime Time);
}
