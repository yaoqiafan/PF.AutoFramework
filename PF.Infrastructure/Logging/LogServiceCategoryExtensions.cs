using PF.Core.Entities.Configuration;
using PF.Core.Entities.Logging;
using PF.Core.Enums;
using PF.Core.Interfaces.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;

namespace PF.Infrastructure.Logging
{
    /// <summary>
    /// 给日志服务加默认分类
    /// </summary>
    public static class LogServiceCategoryExtensions
    {
        /// <summary>
        /// 返回带默认分类的日志服务：没写分类的日志归入 <paramref name="category"/>，写了分类的不变，其余成员原样转发。
        /// 设备 / 模组 / 工站 / 主控基类用它包装注入的日志服务，子类用基类的 _logger 写日志即自动归类。
        /// </summary>
        [return: NotNullIfNotNull(nameof(logger))]
        public static ILogService? WithCategory(this ILogService? logger, string category)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(category);
            return logger switch
            {
                null => null,
                CategorizedLogService c => new CategorizedLogService(c.Inner, category),
                _ => new CategorizedLogService(logger, category),
            };
        }

        /// <summary>同 <see cref="WithCategory"/>，但传入的日志服务已经带默认分类时保留原来的。</summary>
        [return: NotNullIfNotNull(nameof(logger))]
        internal static ILogService? WithFallbackCategory(this ILogService? logger, string category) =>
            logger is CategorizedLogService ? logger : logger.WithCategory(category);

        private sealed class CategorizedLogService(ILogService inner, string category) : ILogService
        {
            public ILogService Inner => inner;

            public void Log(LogLevel level, string message, string? logCategory = null, Exception? exception = null) => inner.Log(level, message, logCategory ?? category, exception);
            public void Debug(string message, string? logCategory = null, Exception? exception = null) => inner.Debug(message, logCategory ?? category, exception);
            public void Info(string message, string? logCategory = null) => inner.Info(message, logCategory ?? category);
            public void Success(string message, string? logCategory = null) => inner.Success(message, logCategory ?? category);
            public void Warn(string message, string? logCategory = null, Exception? exception = null) => inner.Warn(message, logCategory ?? category, exception);
            public void Error(string message, string? logCategory = null, Exception? exception = null) => inner.Error(message, logCategory ?? category, exception);
            public void Fatal(string message, string? logCategory = null, Exception? exception = null) => inner.Fatal(message, logCategory ?? category, exception);

            public void Configure(LogConfiguration configuration) => inner.Configure(configuration);
            public LogConfiguration GetConfiguration() => inner.GetConfiguration();
            public bool ShowDebugInUI { get => inner.ShowDebugInUI; set => inner.ShowDebugInUI = value; }
            public IEnumerable<LogEntry> LogEntries => inner.LogEntries;

            public List<LogEntry> QueryLogs(DateTime start, DateTime end, LogLevel? level = null, string? logCategory = null) => inner.QueryLogs(start, end, level, logCategory);
            public List<LogEntry> QueryLogsToday(LogLevel? level = null, string? logCategory = null) => inner.QueryLogsToday(level, logCategory);
            public List<LogEntry> QueryHistoricalLogs(LogQueryParams queryParams) => inner.QueryHistoricalLogs(queryParams);
            public List<LogEntry> QueryAllHistoricalLogs(DateTime start, DateTime end) => inner.QueryAllHistoricalLogs(start, end);
            public List<LogEntry> QueryAllHistoricalLogs() => inner.QueryAllHistoricalLogs();
            public List<LogEntry> QueryInfoHistoricalLogs(DateTime start, DateTime end) => inner.QueryInfoHistoricalLogs(start, end);
            public List<LogEntry> QueryInfoHistoricalLogs() => inner.QueryInfoHistoricalLogs();
            public List<LogEntry> QueryErrorHistoricalLogs(DateTime start, DateTime end) => inner.QueryErrorHistoricalLogs(start, end);
            public List<LogEntry> QueryErrorHistoricalLogs() => inner.QueryErrorHistoricalLogs();
            public List<LogEntry> QueryWarnHistoricalLogs(DateTime start, DateTime end) => inner.QueryWarnHistoricalLogs(start, end);
            public List<LogEntry> QueryWarnHistoricalLogs() => inner.QueryWarnHistoricalLogs();
            public List<LogEntry> QuerySystemHistoricalLogs(DateTime start, DateTime end) => inner.QuerySystemHistoricalLogs(start, end);
            public List<LogEntry> QuerySystemHistoricalLogs() => inner.QuerySystemHistoricalLogs();

            public void AddCategory(string logCategory, LogLevel minLevel = LogLevel.Info, string? fileNamePrefix = null) => inner.AddCategory(logCategory, minLevel, fileNamePrefix);
            public void RemoveCategory(string logCategory) => inner.RemoveCategory(logCategory);
            public List<string> GetAllCategories() => inner.GetAllCategories();

            public event Action<LogEntry> OnLogAdded { add => inner.OnLogAdded += value; remove => inner.OnLogAdded -= value; }
            public void Clear() => inner.Clear();
            public void ClearCategory(string logCategory) => inner.ClearCategory(logCategory);

            // 只是包装，日志服务的释放由容器负责
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}