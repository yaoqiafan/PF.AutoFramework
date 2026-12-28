using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Layout;
using log4net.Repository.Hierarchy;

using PF.Core.Constants;
using PF.Core.Entities.Configuration;
using PF.Core.Entities.Logging;
using PF.Core.Enums;
using PF.Core.Interfaces.Logging;
using System;
using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Services.Logging
{
    /// <summary>
    /// 高性能统一日志服务 (无UI依赖版)
    /// </summary>
    public class LogService : ILogService, IDisposable
    {
        #region 常量
        private const int MAX_MEMORY_LOG_ENTRIES = 1000; // 内存中保留的最大日志数
        private const string SYSTEM_CATEGORY = "System";

        // log4net 没有 SUCCESS 级别。此前按 INFO 写文件，历史查询读回来就分不出成功日志
        private static readonly Level SuccessLevel = new Level(Level.Info.Value + 5000, "SUCCESS");

        // 历史日志查询正则
        // 正则表达式说明：
        // ^(\d{...})          : 捕获组1 - 时间戳 (yyyy-MM-dd HH:mm:ss,fff)
        // \s+\[.*?\]\s+       : 匹配线程ID，如 [1] 或 [MainThread]，非捕获
        // (ERROR|...|SUCCESS) : 捕获组2 - 日志级别
        // \s+                 : 空格
        // (?:\[(.*?)\]\s+)?   : 非捕获组，内部捕获组3 - 可选的分类 [CategoryName]
        // -\s+                : 分隔符 "- "
        // (.+)$               : 捕获组4 - 消息内容
        private const string HISTORICAL_LOG_PATTERN = @"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3})\s+\[.*?\]\s+(ERROR|WARN|INFO|DEBUG|FATAL|SUCCESS)\s+(?:\[(.*?)\]\s+)?-\s+(.+)$";
        private static readonly Regex LogLineRegex = new Regex(HISTORICAL_LOG_PATTERN,
            RegexOptions.Compiled | RegexOptions.Singleline);
        #endregion

        #region 单例
        private static readonly Lazy<LogService> _instance = new Lazy<LogService>(() => new LogService());
        /// <summary>
        /// 单例实例
        /// </summary>
        public static LogService Instance => _instance.Value;
        #endregion

        #region 私有字段
        private readonly ILog _log4netLogger;
        private LogConfiguration _configuration;
        private bool _disposed;
        private bool _log4netConfigured = false;
        private readonly object _log4netLock = new object();
        private readonly Dictionary<string, ILog> _categoryLoggers = new Dictionary<string, ILog>();
        private readonly object _loggersLock = new object();

        // 内存缓存：LinkedList 实现 O(1) 头插与尾删（最新日志在 Head），避免 List.Insert(0) 的 O(n) 搬移。
        private readonly LinkedList<LogEntry> _memoryLogEntries = new LinkedList<LogEntry>();
        private readonly object _memoryLock = new object();

        // 生产者-消费者队列（Channel 模式，对齐 AlarmService/ProductionDataService）
        private readonly Channel<LogEntry> _logChannel = Channel.CreateBounded<LogEntry>(
            new BoundedChannelOptions(10_000)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
        private readonly CancellationTokenSource _processingCts = new();
        private Task _processingTask;

        // 定时器
        private readonly System.Threading.Timer _cleanupTimer;
        private readonly System.Threading.Timer _flushTimer;
        #endregion

        #region 公共属性
        private volatile bool _showDebugInUI = true;

        /// <inheritdoc/>
        public bool ShowDebugInUI
        {
            get => _showDebugInUI;
            set => _showDebugInUI = value;
        }

        // 注意：接口 ILogService 需要同步修改，将此处类型改为 IEnumerable 或 IReadOnlyList
        // 这里返回副本以保证线程安全
        /// <summary>
        /// LogEntries
        /// </summary>
        public IEnumerable<LogEntry> LogEntries
        {
            get
            {
                lock (_memoryLock)
                {
                    return _memoryLogEntries.ToList();
                }
            }
        }

        /// <summary>
        /// OnLogAdded
        /// </summary>
        public event Action<LogEntry> OnLogAdded;
        #endregion

        #region 构造函数
        /// <summary>
        /// LogService 服务。优先从本地 log_config.json 加载配置，文件不存在时使用默认配置。
        /// </summary>
        public LogService() : this(LogConfiguration.LoadOrDefault(LogConfiguration.GetDefaultFilePath())) { }

        /// <summary>
        /// LogService 服务
        /// </summary>
        public LogService(LogConfiguration configuration)
        {
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

            // 确保基础目录存在
            EnsureBaseDirectory();


            _log4netLogger = _categoryLoggers.ContainsKey("System") ? _categoryLoggers["System"] : LogManager.GetLogger("System");
            // 初始化log4net
            InitializeLog4Net();


            // 启动处理任务
            StartProcessingTask();

            // 初始化定时器
            _cleanupTimer = new System.Threading.Timer(
                CleanupOldLogs,
                null,
                TimeSpan.FromHours(1),
                TimeSpan.FromDays(1));

            _flushTimer = new System.Threading.Timer(
                FlushLogs,
                null,
                TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(30));
        }

        private void EnsureBaseDirectory()
        {
            try
            {
                var basePath = GetAbsolutePath(_configuration.BasePath);
                if (!Directory.Exists(basePath))
                {
                    Directory.CreateDirectory(basePath);
                }

                // 为每个分类创建子目录（优先使用 BasePathOverride）
                foreach (var category in _configuration.GetFileLogCategories())
                {
                    var cfg = _configuration.GetCategoryConfig(category);
                    var categoryPath = !string.IsNullOrEmpty(cfg.BasePathOverride)
                        ? GetAbsolutePath(cfg.BasePathOverride)
                        : Path.Combine(basePath, category);
                    if (!Directory.Exists(categoryPath))
                    {
                        Directory.CreateDirectory(categoryPath);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"创建日志目录失败: {ex.Message}");
            }
        }

        private void InitializeLog4Net()
        {
            lock (_log4netLock)
            {
                if (_log4netConfigured)
                {
                    return;
                }

                try
                {
                    var hierarchy = (Hierarchy)LogManager.GetRepository();

                    // 清空现有配置
                    hierarchy.ResetConfiguration();

                    // 配置根记录器
                    hierarchy.Root.Level = Level.All;

                    // 添加控制台Appender
                    if (_configuration.EnableConsoleLogging)
                    {
                        var consoleAppender = CreateConsoleAppender();
                        hierarchy.Root.AddAppender(consoleAppender);
                    }

                    // 清空之前的记录器
                    lock (_loggersLock)
                    {
                        _categoryLoggers.Clear();
                    }

                    // 为每个分类创建独立的记录器和Appender
                    if (_configuration.EnableFileLogging)
                    {
                        foreach (var category in _configuration.GetFileLogCategories())
                        {
                            CreateLoggerForCategory(category);
                        }
                    }

                    // 应用配置
                    hierarchy.Configured = true;
                    _log4netConfigured = true;

                    // 记录初始化日志
                    // 直接调用内部方法，避免触发 LogAdded 事件循环
                    RecordToLog4Net(new LogEntry
                    {
                        Level = LogLevel.Info,
                        Message = "Log4Net初始化完成",
                        Category = SYSTEM_CATEGORY,
                        Timestamp = DateTime.Now
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Log4Net初始化失败: {ex.Message}");
                    ConfigureFallbackLogging();
                }
            }
        }

        private void CreateLoggerForCategory(string category)
        {
            try
            {
                var config = _configuration.GetCategoryConfig(category);
                if (!config.EnableFileLog)
                {
                    return;
                }

                var categoryPath = !string.IsNullOrEmpty(config.BasePathOverride)
                    ? GetAbsolutePath(config.BasePathOverride)
                    : Path.Combine(GetAbsolutePath(_configuration.BasePath), category);

                if (!Directory.Exists(categoryPath))
                {
                    Directory.CreateDirectory(categoryPath);
                }

                var currentDate = DateTime.Now;
                string logFileName;
                if (_configuration.SplitByHour)
                {
                    logFileName = $"{config.FileNamePrefix}_{currentDate:yyyy-MM-dd-HH}.log";
                }
                else
                {
                    logFileName = $"{config.FileNamePrefix}_{currentDate:yyyy-MM-dd}.log";
                }

                var logFilePath = Path.Combine(categoryPath, logFileName);
                var logger = LogManager.GetLogger(category);

                var appender = new RollingFileAppender
                {
                    File = logFilePath,
                    AppendToFile = true,
                    StaticLogFileName = true,
                    PreserveLogFileNameExtension = true,
                    Layout = new PatternLayout("%date [%thread] %-5level [%property{Category}] - %message%newline"),
                    Threshold = Level.Debug,
                    Encoding = Encoding.UTF8,
                    RollingStyle = RollingFileAppender.RollingMode.Size,
                    MaximumFileSize = $"{config.MaxFileSizeMB}MB",
                    MaxSizeRollBackups = config.MaxBackups,
                    CountDirection = 1
                };

                appender.ActivateOptions();

                var loggerImpl = (Logger)logger.Logger;
                loggerImpl.AddAppender(appender);
                loggerImpl.Level = Level.Debug;

                lock (_loggersLock)
                {
                    _categoryLoggers[category] = logger;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"创建分类{category}的记录器失败: {ex.Message}");
            }
        }


        private IAppender CreateConsoleAppender()
        {
            var consoleAppender = new ConsoleAppender
            {
                Layout = new PatternLayout("%date [%thread] %-5level [%property{Category}] - %message%newline"),
                Threshold = ConvertToLog4NetLevel(_configuration.MinimumLevel)
            };
            consoleAppender.ActivateOptions();
            return consoleAppender;
        }

        private void ConfigureFallbackLogging()
        {
            try
            {
                var hierarchy = (Hierarchy)LogManager.GetRepository();
                hierarchy.ResetConfiguration();

                var consoleAppender = new ConsoleAppender
                {
                    Layout = new PatternLayout("%date [%thread] %-5level - %message%newline")
                };
                consoleAppender.ActivateOptions();

                hierarchy.Root.AddAppender(consoleAppender);
                hierarchy.Root.Level = Level.All;
                hierarchy.Configured = true;
                _log4netConfigured = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[LogService] log4net 初始化失败: {ex.Message}");
            }
        }

        private string GetAbsolutePath(string path)
        {
            if (Path.IsPathRooted(path))
            {
                return path;
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path);
        }

        private void StartProcessingTask()
        {
            // Task.Run 接收 Func<Task> 时自动解包，LongRunning 对 async 方法无效（首个 await 后线程即归还），
            // 改用普通 Task.Run，线程池调度即可满足日志文件写入吞吐。
            _processingTask = Task.Run(ProcessLogQueueAsync, _processingCts.Token);
        }
        #endregion

        #region ILogService 实现 - 基础日志方法
        /// <summary>
        /// 配置
        /// </summary>
        public void Configure(LogConfiguration configuration)
        {
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            EnsureBaseDirectory();
            lock (_log4netLock)
            {
                _log4netConfigured = false;
                InitializeLog4Net();
            }
            _configuration.Save(LogConfiguration.GetDefaultFilePath());
        }

        /// <summary>
        /// 获取Configuration
        /// </summary>
        public LogConfiguration GetConfiguration()
        {
            return _configuration;
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Log(LogLevel level, string message, string category = null, Exception exception = null)
        {
            if (!ShouldLog(level, category))
                return;

            var entry = new LogEntry
            {
                Level = level,
                Message = message,
                Category = ResolveCategory(category),
                Exception = exception,
                Timestamp = DateTime.Now
            };

            // TryWrite 快速失败：Channel 满或已关闭时（数据库/磁盘持续阻塞，或 Dispose 之后）
            // 不阻塞调用方（Log 是同步方法）；非 Debug 级别的日志回退到同步写以尽力保留，Debug 级别直接丢弃。
            if (!_logChannel.Writer.TryWrite(entry) && entry.Level != LogLevel.Debug)
            {
                ProcessLogEntrySync(entry);
            }
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Debug(string message, string category = null, Exception exception = null) => Log(LogLevel.Debug, message, category, exception);
        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Info(string message, string category = null) => Log(LogLevel.Info, message, category);
        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Success(string message, string category = null) => Log(LogLevel.Success, message, category);
        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Warn(string message, string category = null, Exception exception = null) => Log(LogLevel.Warn, message, category, exception);
        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Error(string message, string category = null, Exception exception = null) => Log(LogLevel.Error, message, category, exception);
        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Fatal(string message, string category = null, Exception exception = null) => Log(LogLevel.Fatal, message, category, exception);
        #endregion

        #region 分类管理
        /// <summary>
        /// 添加Category
        /// </summary>
        public void AddCategory(string category, LogLevel minLevel = LogLevel.Info, string fileNamePrefix = null)
        {
            _configuration.AddCategory(category, minLevel, fileNamePrefix);
            lock (_log4netLock)
            {
                _log4netConfigured = false;
                InitializeLog4Net();
            }
            _configuration.Save(LogConfiguration.GetDefaultFilePath());
        }

        /// <summary>
        /// 移除Category
        /// </summary>
        public void RemoveCategory(string category)
        {
            _configuration.RemoveCategory(category);
            lock (_log4netLock)
            {
                _log4netConfigured = false;
                InitializeLog4Net();
            }
            _configuration.Save(LogConfiguration.GetDefaultFilePath());
        }

        /// <summary>
        /// 获取AllCategories
        /// </summary>
        public List<string> GetAllCategories()
        {
            return _configuration.Categories.Keys.ToList();
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public void ClearCategory(string category)
        {
            category = ResolveCategory(category);
            lock (_memoryLock)
            {
                // LinkedList 无 RemoveAll，先选出待删节点再逐个移除（O(n) 遍历 + O(1) 删除）。
                var nodesToRemove = _memoryLogEntries
                    .Where(x => x.Category == category)
                    .ToList();
                foreach (var node in nodesToRemove)
                    _memoryLogEntries.Remove(node);
            }
        }
        #endregion

        #region 查询功能
        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryLogs(DateTime start, DateTime end, LogLevel? level = null, string category = null)
        {
            lock (_memoryLock)
            {
                var query = _memoryLogEntries.AsEnumerable()
                    .Where(x => x.Timestamp >= start && x.Timestamp <= end);

                if (level.HasValue)
                    query = query.Where(x => x.Level == level.Value);

                if (!string.IsNullOrEmpty(category))
                {
                    category = ResolveCategory(category);
                    query = query.Where(x => x.Category == category);
                }

                return query.OrderByDescending(x => x.Timestamp).ToList();
            }
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryLogsToday(LogLevel? level = null, string category = null)
        {
            var today = DateTime.Today;
            return QueryLogs(today, today.AddDays(1), level, category);
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryHistoricalLogs(LogQueryParams queryParams)
        {
            var results = new List<LogEntry>();
            try
            {
                var logBasePath = GetAbsolutePath(_configuration.HistoricalLogPath ?? _configuration.BasePath);
                if (!Directory.Exists(logBasePath))
                    return results;

                var directories = GetHistoricalLogDirectories(logBasePath);
                var filesToRead = CollectLogFiles(directories, queryParams.Categories, queryParams.StartTime, queryParams.EndTime);

                var allLogs = new ConcurrentBag<LogEntry>();
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2)
                };

                Parallel.ForEach(filesToRead, parallelOptions, file =>
                {
                    foreach (var logEntry in ReadLogFile(file, queryParams))
                    {
                        allLogs.Add(logEntry);
                    }
                });

                results = allLogs.ToList();
                if (queryParams.OrderByDescending)
                    results = results.OrderByDescending(log => log.Timestamp).ToList();
                else
                    results = results.OrderBy(log => log.Timestamp).ToList();

                if (queryParams.MaxResults.HasValue && results.Count > queryParams.MaxResults.Value)
                    results = results.Take(queryParams.MaxResults.Value).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"查询历史日志异常: {ex.Message}");
            }
            return results;
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryAllHistoricalLogs(DateTime start, DateTime end)
        {
            return QueryHistoricalLogs(new LogQueryParams { StartTime = start, EndTime = end });
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryAllHistoricalLogs()
        {
            return QueryHistoricalLogs(LogQueryParams.ForToday());
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryInfoHistoricalLogs(DateTime start, DateTime end)
        {
            return QueryHistoricalLogs(new LogQueryParams
            {
                StartTime = start,
                EndTime = end,
                LogLevels = new[] { LogLevel.Info, LogLevel.Success }
            });
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryInfoHistoricalLogs()
        {
            return QueryInfoHistoricalLogs(DateTime.Today, DateTime.Today.AddDays(1));
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryErrorHistoricalLogs(DateTime start, DateTime end)
        {
            return QueryHistoricalLogs(new LogQueryParams
            {
                StartTime = start,
                EndTime = end,
                LogLevels = new[] { LogLevel.Error, LogLevel.Fatal }
            });
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryErrorHistoricalLogs()
        {
            return QueryErrorHistoricalLogs(DateTime.Today, DateTime.Today.AddDays(1));
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryWarnHistoricalLogs(DateTime start, DateTime end)
        {
            return QueryHistoricalLogs(new LogQueryParams
            {
                StartTime = start,
                EndTime = end,
                LogLevels = new[] { LogLevel.Warn }
            });
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QueryWarnHistoricalLogs()
        {
            return QueryWarnHistoricalLogs(DateTime.Today, DateTime.Today.AddDays(1));
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QuerySystemHistoricalLogs(DateTime start, DateTime end)
        {
            return QueryHistoricalLogs(new LogQueryParams
            {
                StartTime = start,
                EndTime = end,
                LogLevels = new[] { LogLevel.Debug },
                Categories = new[] { "System" }
            });
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public List<LogEntry> QuerySystemHistoricalLogs()
        {
            return QuerySystemHistoricalLogs(DateTime.Today, DateTime.Today.AddDays(1));
        }
        #endregion

        #region 历史日志查询辅助方法
        private List<DirectoryInfo> GetHistoricalLogDirectories(string basePath)
        {
            var directories = new List<DirectoryInfo>();
            try
            {
                var rootDir = new DirectoryInfo(basePath);
                if (rootDir.Exists)
                {
                    var dateDirs = rootDir.GetDirectories("*", SearchOption.TopDirectoryOnly);
                    foreach (var dir in dateDirs)
                    {
                        directories.Add(dir);
                    }
                }
                return directories.OrderBy(d => d.Name).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"获取日志目录失败: {ex.Message}");
                return directories;
            }
        }

        private List<FileInfo> CollectLogFiles(List<DirectoryInfo> directories, string[] categories, DateTime startTime, DateTime endTime)
        {
            var filesToRead = new List<FileInfo>();

            // 正则匹配文件名末尾的时间戳：_yyyy-MM-dd-HH.log 或 _yyyy-MM-dd.log
            // 对应 LogService.CreateLoggerForCategory 中的生成规则
            var dateRegex = new Regex(@"_(\d{4}-\d{2}-\d{2}(?:-\d{2})?)\.log$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

            foreach (var directory in directories)
            {
                // 获取所有日志文件
                var allFiles = directory.GetFiles("*.log", SearchOption.AllDirectories);

                // 文件名里的日期是程序启动那天：跨天运行时，零点以后的日志仍写在这个文件里，不能只按文件名判断覆盖范围。
                // 每组最新的文件可能还在写（写入期间目录里的修改时间不会及时更新），按没有结束时间处理
                string GroupKey(FileInfo f) => Path.Combine(f.DirectoryName ?? string.Empty, dateRegex.Replace(f.Name, string.Empty));
                var newestFiles = allFiles.Where(f => dateRegex.IsMatch(f.Name))
                    .GroupBy(GroupKey, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase).First().FullName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (var file in allFiles)
                {
                    // --- 1. 时间过滤 (Time Filter) ---
                    var match = dateRegex.Match(file.Name);
                    if (match.Success)
                    {
                        string dateStr = match.Groups[1].Value;
                        bool isHourly = dateStr.Length > 10; // "yyyy-MM-dd" 是10位，超过即包含小时

                        if (DateTime.TryParseExact(dateStr, isHourly ? "yyyy-MM-dd-HH" : "yyyy-MM-dd",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime fileStartTime))
                        {
                            // 计算文件的覆盖范围
                            // 按天分割的文件覆盖 [fileTime, fileTime + 1天)
                            // 按小时分割的文件覆盖 [fileTime, fileTime + 1小时)
                            DateTime fileEndTime = isHourly ? fileStartTime.AddHours(1) : fileStartTime.AddDays(1);
                            if (newestFiles.Contains(file.FullName)) fileEndTime = DateTime.MaxValue;
                            else if (file.LastWriteTime.AddSeconds(1) > fileEndTime) fileEndTime = file.LastWriteTime.AddSeconds(1);

                            // 判断【文件时间段】与【查询时间段】是否有交集
                            // 逻辑：如果 (文件结束时间 <= 查询开始) 或 (文件开始时间 >= 查询结束)，则无交集，跳过
                            if (fileEndTime <= startTime || fileStartTime >= endTime)
                            {
                                continue;
                            }
                        }
                    }

                    // --- 2. 分类过滤 (Category Filter) ---
                    if (categories == null || categories.Length == 0)
                    {
                        filesToRead.Add(file);
                    }
                    else
                    {
                        // 旧日志按文件名归到现在的分类；没有单独文件的分类写在 System 文件里，所以 System 文件总要读
                        string fileCategory = ResolveCategory(ExtractCategoryFromFileName(file.Name));
                        bool isMatch = fileCategory == SYSTEM_CATEGORY || categories.Any(c => ResolveCategory(c) == fileCategory);
                        foreach (var category in categories)
                        {
                            var config = _configuration.GetCategoryConfig(ResolveCategory(category));
                            var prefix = config.FileNamePrefix;

                            if (!string.IsNullOrEmpty(prefix))
                            {
                                // 修正建议：原代码使用 $".{prefix}."，但 LogService 生成文件通常用的是下划线 "_"
                                // 建议改为宽松匹配，只要文件名包含前缀即可
                                if (file.Name.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                                {
                                    isMatch = true;
                                    break; // 只要匹配到一个分类即可
                                }
                            }
                        }

                        if (isMatch)
                        {
                            filesToRead.Add(file);
                        }
                    }
                }
            }

            return filesToRead.DistinctBy(f => f.FullName).ToList();
        }

        private IEnumerable<LogEntry> ReadLogFile(FileInfo file, LogQueryParams queryParams)
        {
            var results = new List<LogEntry>();
            LogEntry currentEntry = null;

            try
            {
                // 使用 FileShare.ReadWrite 打开，防止文件正在被 Log4Net 写入时出现占用错误
                using (var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        // 跳过空行
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        var match = Regex.Match(line, HISTORICAL_LOG_PATTERN);

                        if (match.Success)
                        {
                            // --- 发现新日志行，先保存上一条 ---
                            if (currentEntry != null)
                            {
                                if (IsMatchFilter(currentEntry, queryParams))
                                {
                                    results.Add(currentEntry);
                                }
                            }

                            // --- 解析新日志行 ---

                            // 1. 解析时间
                            if (!DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss,fff",
                                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime timestamp))
                            {
                                continue; // 时间解析失败，跳过
                            }

                            // 2. 快速时间过滤（如果在查询范围之外，标记为 null 或跳过）
                            // 注意：为了支持多行消息的追加，这里建议先解析，在添加到列表时再过滤
                            // 但为了性能，如果确定不需要该行，可以不创建对象。
                            // 这里我们创建一个对象，最后统一判定。

                            // 3. 解析级别
                            if (!Enum.TryParse(match.Groups[2].Value, true, out Core.Enums.LogLevel level))
                            {
                                level = Core.Enums.LogLevel.Info;
                            }

                            // 4. 解析分类 (优先取日志行内的 [Category]，取不到则从文件名提取)
                            string category = match.Groups[3].Success && !string.IsNullOrWhiteSpace(match.Groups[3].Value)
                                ? match.Groups[3].Value.Trim()
                                : ExtractCategoryFromFileName(file.Name);

                            // 5. 获取消息
                            string message = match.Groups[4].Value;

                            // 初始化当前日志条目
                            currentEntry = new LogEntry
                            {
                                Timestamp = timestamp,
                                Level = level,
                                Category = ResolveCategory(category),
                                Message = message
                            };
                        }
                        else
                        {
                            // --- 没有匹配正则，说明是上一条日志的后续内容（如异常堆栈） ---
                            if (currentEntry != null)
                            {
                                currentEntry.Message += Environment.NewLine + line;
                            }
                        }
                    }

                    // 循环结束，添加最后一条日志
                    if (currentEntry != null)
                    {
                        if (IsMatchFilter(currentEntry, queryParams))
                        {
                            results.Add(currentEntry);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // 记录读取错误，或者在调试输出中显示
                System.Diagnostics.Debug.WriteLine($"读取日志文件 {file.Name} 失败: {ex.Message}");
            }

            return results;
        }

        // 辅助方法：判断日志是否符合查询条件
        private bool IsMatchFilter(LogEntry entry, LogQueryParams queryParams)
        {
            if (queryParams == null) return true;

            // 1. 时间过滤
            if (entry.Timestamp < queryParams.StartTime || entry.Timestamp > queryParams.EndTime)
                return false;

            // 2. 分类过滤（同一个文件里可能有多个分类）
            if (queryParams.Categories is { Length: > 0 } && !queryParams.Categories.Any(c => ResolveCategory(c) == entry.Category))
                return false;

            // 3. 关键词过滤 (不区分大小写)
            if (!string.IsNullOrEmpty(queryParams.Keyword))
            {
                bool messageContains = entry.Message?.IndexOf(queryParams.Keyword, StringComparison.OrdinalIgnoreCase) >= 0;
                bool categoryContains = entry.Category?.IndexOf(queryParams.Keyword, StringComparison.OrdinalIgnoreCase) >= 0;

                if (!messageContains && !categoryContains)
                    return false;
            }

            return true;
        }

        private string ExtractCategoryFromFileName(string fileName)
        {
            try
            {
                // 匹配规则：提取下划线+日期之前的部分
                // 例如: System_2026-02-12.log -> System
                var match = Regex.Match(fileName, @"^(.*)_\d{4}-\d{2}-\d{2}(?:-\d{2})?\.log$", RegexOptions.IgnoreCase);

                if (match.Success)
                {
                    return match.Groups[1].Value;
                }

                // 备用简单的 Split
                var parts = fileName.Split('_');
                if (parts.Length > 1)
                {
                    return parts[0];
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[LogService] 日志文件名解析失败: {ex.Message}"); }

            return SYSTEM_CATEGORY;
        }

        private LogEntry CreateLogEntry(StringBuilder message, DateTime time, LogLevel level, string category)
        {
            return new LogEntry
            {
                Message = message.ToString(),
                Timestamp = time,
                Level = level,
                Category = category
            };
        }

        private bool ShouldIncludeEntry(LogEntry entry, LogQueryParams queryParams)
        {
            if (entry.Timestamp < queryParams.StartTime || entry.Timestamp > queryParams.EndTime) return false;
            if (queryParams.LogLevels != null && queryParams.LogLevels.Length > 0 && !queryParams.LogLevels.Contains(entry.Level)) return false;
            if (queryParams.Categories != null && queryParams.Categories.Length > 0 && !queryParams.Categories.Any(c => ResolveCategory(c) == entry.Category)) return false;
            if (!string.IsNullOrEmpty(queryParams.Keyword) && !entry.Message.Contains(queryParams.Keyword, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private LogLevel ParseLogLevel(string levelStr)
        {
            return levelStr.ToUpper() switch
            {
                "DEBUG" => LogLevel.Debug,
                "INFO" => LogLevel.Info,
                "WARN" => LogLevel.Warn,
                "ERROR" => LogLevel.Error,
                "FATAL" => LogLevel.Fatal,
                _ => LogLevel.Info
            };
        }
        #endregion

        #region 核心处理逻辑
        private async Task ProcessLogQueueAsync()
        {
            // 外层 while 重启外壳：即使处理单条日志或枚举器意外抛出，
            // worker 也会重启而非永久退出（否则此后所有日志都会被静默丢弃或转为同步阻塞）。
            while (!_disposed)
            {
                try
                {
                    await foreach (var entry in _logChannel.Reader.ReadAllAsync(_processingCts.Token))
                    {
                        try
                        {
                            ProcessLogEntry(entry);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Trace.WriteLine($"[LogService] 处理日志条目失败: {ex.Message}");
                        }
                    }
                    // ReadAllAsync 正常结束 = Channel 已 Complete（Dispose 流程），退出循环
                    break;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.WriteLine($"[LogService] 日志处理 worker 异常，准备重启: {ex.Message}");
                }
            }
        }

        private void ProcessLogEntry(LogEntry entry)
        {
            // 1. 记录到文件 (log4net) —— 全量落盘，不受 UI 显示级别限制
            RecordToLog4Net(entry);

            // 2. UI 可见性判断：仅满足分类 MinLevel 的日志进入内存缓存和事件通知
            if (!ShouldShowInUI(entry.Level, entry.Category))
                return;

            // 3. 添加到内存缓存 (仅最近N条) —— 最新日志在 Head（AddFirst，O(1)）
            lock (_memoryLock)
            {
                _memoryLogEntries.AddFirst(entry);
                while (_memoryLogEntries.Count > MAX_MEMORY_LOG_ENTRIES)
                {
                    _memoryLogEntries.RemoveLast();
                }
            }

            // 4. 触发事件 (通知 ViewModel)
            OnLogAdded?.Invoke(entry);
        }

        private void ProcessLogEntrySync(LogEntry entry)
        {
            ProcessLogEntry(entry);
        }

        /// <summary>旧分类名归到现在的分类（见 <see cref="LogCategories.Normalize"/>）；配置里明确登记过的分类保持原样。</summary>
        private string ResolveCategory(string category) =>
            category != null && _configuration.Categories.ContainsKey(category) ? category : LogCategories.Normalize(category);

        /// <summary>
        /// 判断日志是否应该进入处理队列（Debug 及以上全量放行，确保文件后台记录）。
        /// UI 显示过滤在 <see cref="ShouldShowInUI"/> 中单独控制。
        /// </summary>
        private bool ShouldLog(LogLevel level, string category)
        {
            return level >= LogLevel.Debug;
        }

        /// <summary>
        /// 判断日志是否应在 UI 界面显示（内存缓存 + 事件通知）。
        /// </summary>
        private bool ShouldShowInUI(LogLevel level, string category)
        {
            if (level == LogLevel.Debug && !_showDebugInUI) return false;
            if (level < _configuration.MinimumLevel) return false;
            var config = _configuration.GetCategoryConfig(ResolveCategory(category));
            return level >= config.MinLevel;
        }

        private Level ConvertToLog4NetLevel(LogLevel level)
        {
            return level switch
            {
                LogLevel.Debug => Level.Debug,
                LogLevel.Info => Level.Info,
                LogLevel.Success => SuccessLevel,
                LogLevel.Warn => Level.Warn,
                LogLevel.Error => Level.Error,
                LogLevel.Fatal => Level.Fatal,
                _ => Level.Info
            };
        }
        #endregion

        #region Log4Net集成
        private void RecordToLog4Net(LogEntry entry)
        {
            try
            {
                ILog logger = null;
                lock (_loggersLock)
                {
                    if (_categoryLoggers.TryGetValue(entry.Category, out var categoryLogger))
                    {
                        logger = categoryLogger;
                    }
                }
                if (logger == null) logger = _log4netLogger;

                // 布局里的分类取自这里：没有单独文件的分类写进 System 文件时，仍保留自己的分类名
                ThreadContext.Properties["Category"] = entry.Category;

                string logMessage = entry.Message;
                if (entry.Exception != null)
                {
                    // 堆栈不再手工拼接：布局里没有 %exception 时 log4net 会在消息后自动写出完整的异常（含堆栈），
                    // 此前两边都写，每个异常的堆栈在日志文件里出现两遍
                    logMessage = $"{entry.Message} | Exception: {entry.Exception.Message}";
                }

                switch (entry.Level)
                {
                    case LogLevel.Debug: logger.Debug(logMessage, entry.Exception); break;
                    case LogLevel.Info: logger.Info(logMessage, entry.Exception); break;
                    case LogLevel.Success: logger.Logger.Log(typeof(LogService), SuccessLevel, logMessage, entry.Exception); break;
                    case LogLevel.Warn: logger.Warn(logMessage, entry.Exception); break;
                    case LogLevel.Error: logger.Error(logMessage, entry.Exception); break;
                    case LogLevel.Fatal: logger.Fatal(logMessage, entry.Exception); break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Log4Net记录失败: {ex.Message}");
            }
        }

        private void FlushLogs(object state)
        {
            try
            {
                var repository = LogManager.GetRepository() as Hierarchy;
                if (repository != null)
                {
                    foreach (var appender in repository.GetAppenders())
                    {
                        if (appender is BufferingAppenderSkeleton bufferingAppender)
                        {
                            bufferingAppender.Flush();
                        }
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[LogService] 刷新日志缓冲区失败: {ex.Message}"); }
        }
        #endregion

        #region 清理和释放
        /// <summary>
        /// 初始化实例
        /// </summary>
        public void Clear()
        {
            lock (_memoryLock)
            {
                _memoryLogEntries.Clear();
            }
        }

        private void CleanupOldLogs(object state)
        {
            if (!_configuration.AutoDeleteLogs || _configuration.AutoDeleteIntervalDays < 1) return;
            try
            {
                var basePath = GetAbsolutePath(_configuration.BasePath);
                if (Directory.Exists(basePath))
                {
                    var cutoffDate = DateTime.Now.AddDays(-_configuration.AutoDeleteIntervalDays);
                    CleanupDirectory(basePath, cutoffDate);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"清理旧日志失败: {ex.Message}");
            }
        }

        private void CleanupDirectory(string directoryPath, DateTime cutoffDate)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(directoryPath))
                    CleanupDirectory(dir, cutoffDate);

                foreach (var file in Directory.GetFiles(directoryPath, "*.log"))
                {
                    try
                    {
                        var fileInfo = new FileInfo(file);
                        if (fileInfo.LastWriteTime < cutoffDate) fileInfo.Delete();
                    }
                    catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[LogService] 日志文件删除失败: {ex.Message}"); }
                }

                try
                {
                    if (!Directory.EnumerateFileSystemEntries(directoryPath).Any())
                        Directory.Delete(directoryPath);
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[LogService] 日志目录删除失败: {ex.Message}"); }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[LogService] 日志目录清理失败: {ex.Message}"); }
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _logChannel.Writer.Complete();
            // 先等待消费循环排空（不取消，让 ReadAllAsync 自然结束），
            // 排空超时后再 Cancel 强制回收资源——避免 Cancel 抢先打断排空导致关机丢日志。
            try { _processingTask?.Wait(TimeSpan.FromSeconds(5)); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[LogService] Dispose 排空等待异常: {ex.Message}"); }
            _processingCts.Cancel();
            _cleanupTimer?.Dispose();
            _flushTimer?.Dispose();
            _processingCts.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// 异步释放：用 WaitAsync 替换同步 Dispose 的 .Wait(5s) 阻塞（消除关机路径的线程池线程占用）。
        /// Window_Closing 退出路径应优先调用本方法，让日志排空后再退出。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _logChannel.Writer.Complete();

            try
            {
                // WaitAsync 超时抛 TimeoutException（不同于 Wait 的静默超时），捕获并告警。
                if (_processingTask != null)
                    await _processingTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                // 排空超时——日志可能在关机时部分丢失。此刻队列已 CompleteAdding，
                // 无法再走自身日志管道，退化为调试输出留痕。
                System.Diagnostics.Debug.WriteLine("[LogService] DisposeAsync 超时：日志队列未在 5s 内排空，可能部分丢失");
            }
            catch (Exception ex)
            {
                // 消费循环自身异常兜底，不得阻断退出链
                System.Diagnostics.Debug.WriteLine($"[LogService] DisposeAsync 等待消费循环时异常: {ex.Message}");
            }

            _processingCts.Cancel();
            _cleanupTimer?.Dispose();
            _flushTimer?.Dispose();
            _processingCts.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
        #endregion

        #region 工厂方法
        /// <summary>
        /// Factory 工厂
        /// </summary>
        public static class Factory
        {
            private static ILogService _service;
            private static readonly object _lock = new();

            /// <summary>
            /// GetService 服务
            /// </summary>
            public static ILogService GetService(LogConfiguration configuration = null)
            {
                lock (_lock)
                {
                    if (_service == null)
                    {
                        _service = new LogService(configuration ?? LogConfiguration.LoadOrDefault(LogConfiguration.GetDefaultFilePath()));
                    }
                    else if (configuration != null)
                    {
                        _service.Configure(configuration);
                    }
                    return _service;
                }
            }
        }
        #endregion
    }
}