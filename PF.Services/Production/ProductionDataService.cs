using PF.Core.Constants;
using Microsoft.EntityFrameworkCore;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using PF.Core.Interfaces.Production;
using PF.Data;
using PF.Data.Entity.Category;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace PF.Services.Production
{
    /// <summary>
    /// 生产过程数据服务实现。
    /// <para>写入模式：Channel（有界队列 10000）+ 单消费者后台线程，RecordAsync 非阻塞立即返回。</para>
    /// <para>读取模式：每次查询 new 独立 DbContext（线程安全），AsNoTracking 优化只读性能。</para>
    /// <para>多数据库：通过注入 DbContextOptions&lt;ProductionDbContext&gt; 切换后端，服务代码不感知。</para>
    /// </summary>
    public class ProductionDataService : IProductionDataService, IDisposable
    {
        private readonly DbContextOptions<ProductionDbContext> _dbOptions;

        // 写入专用（单消费者线程，无并发问题）
        private ProductionDbContext? _writeContext;
        private readonly Channel<ProductionDataEntity> _writeChannel =
            Channel.CreateBounded<ProductionDataEntity>(new BoundedChannelOptions(10000)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = false,
                SingleReader = true
            });

        private readonly CancellationTokenSource _cts = new();
        private Task? _consumerTask;
        private bool _disposed;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        // Excel 单元格文本上限，超出 NPOI 抛 ArgumentException 导致整次导出失败
        private const int ExcelCellMaxLength = 32767;

        /// <summary>
        /// DataRecorded
        /// </summary>
        public event EventHandler<ProductionDataRecordedEventArgs>? DataRecorded;

        /// <summary>
        /// ProductionDataService 服务
        /// </summary>
        public ProductionDataService(DbContextOptions<ProductionDbContext> dbOptions)
        {
            _dbOptions = dbOptions ?? throw new ArgumentNullException(nameof(dbOptions));
        }

        // ══════════════════════════════════════════════════════
        //  初始化
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// 初始化
        /// </summary>
        /// <remarks>
        /// 幂等：只有第一次成功的调用会建表并启动消费者，之后的调用直接返回；失败可重试。
        /// <para>消费者只在这里启动。此前唯一调用方是 UI 模块 ProductionRecordModule（fire-and-forget）：
        /// 项目不装该模块、或初始化抛异常，数据就只进队列不落库，攒满 10000 条后 RecordAsync 永久阻塞，
        /// 调用它的工站线程停在记录那一步。重复调用则会起两个消费者共用一个 DbContext。
        /// 现由 PFApplicationBase 在启动加载阶段调用。</para>
        /// </remarks>
        public async Task InitializeAsync()
        {
            await _initLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_consumerTask != null) return;

                // 建表（若不存在）
                await using var ctx = new ProductionDbContext(_dbOptions);
                await ctx.Database.EnsureCreatedAsync().ConfigureAwait(false);

                // 创建写专用 DbContext 并启动消费者线程
                _writeContext = new ProductionDbContext(_dbOptions);
                // Task.Run 接收 Func<Task> 时自动解包，返回内层 Task，
                // Dispose 时的 Wait(5s) 才能真正等待消费循环结束。
                // （原 Task.Factory.StartNew 未 Unwrap，_consumerTask 在首个 await 即"完成"，
                //   Wait 从未等过消费循环；LongRunning + async 也是无效组合——首个 await 后专用线程即归还。）
                _consumerTask = Task.Run(ConsumeAsync, _cts.Token);
            }
            finally
            {
                _initLock.Release();
            }
        }

        private readonly SemaphoreSlim _initLock = new(1, 1);

        // ══════════════════════════════════════════════════════
        //  写入
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// 初始化实例
        /// </summary>
        public async Task RecordAsync<TData>(TData data, string? recordType = null)
        {
            var entity = new ProductionDataEntity
            {
                ID = Guid.NewGuid().ToString(),
                // 中文不转义：默认编码器会把中文存成 \uXXXX，关键字搜索中文永远搜不到，导出的 CSV/Excel 也无法阅读
                JsonValue = JsonSerializer.Serialize(data, JsonOptions),
                TypeFullName = typeof(TData).FullName,
                RecordType = recordType,
                RecordTime = DateTime.Now,
                CreateTime = DateTime.Now
            };

            await _writeChannel.Writer.WriteAsync(entity, _cts.Token);
        }

        // 后台消费者：单线程写入，保证 DbContext 线程安全
        private async Task ConsumeAsync()
        {
            try
            {
                await foreach (var entity in _writeChannel.Reader.ReadAllAsync(_cts.Token))
                {
                    try
                    {
                        _writeContext!.ProductionData.Add(entity);
                        await _writeContext.SaveChangesAsync(_cts.Token);
                        _writeContext.Entry(entity).State = EntityState.Detached;

                        // 触发实时推送（UI 需 Dispatcher.InvokeAsync 切线程）
                        DataRecorded?.Invoke(this, new ProductionDataRecordedEventArgs
                        {
                            Record = MapToRecord(entity)
                        });
                    }
                    catch (Exception ex)
                    {
                        // 写失败的实体仍以 Added 留在长生命周期的 _writeContext 里：不清掉的话，
                        // 之后每一次 SaveChanges 都会连带重试它并再次失败——一次"database is locked"
                        // 就让此后所有生产数据全部写不进去，直到重启。此前还只输出到调试器，现场毫无痕迹
                        _writeContext?.ChangeTracker.Clear();
                        Logging.LogService.Instance?.Error(
                            $"[ProductionDataService] 生产数据写入失败，本条已丢弃（类型 {entity.TypeFullName}，记录类型 {entity.RecordType}，" +
                            $"时间 {entity.RecordTime:yyyy-MM-dd HH:mm:ss.fff}）：{ex.Message}。数据内容：{entity.JsonValue}",
                            "ProductionData", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        // ══════════════════════════════════════════════════════
        //  查询
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// QueryAsync异步操作
        /// </summary>
        public async Task<IReadOnlyList<ProductionRecord>> QueryAsync(ProductionQueryFilter filter)
        {
            await using var ctx = new ProductionDbContext(_dbOptions);
            var q = BuildQuery(ctx, filter).OrderByDescending(x => x.RecordTime).AsQueryable();
            // 必须先排序再截断：此前 Take 在排序之前，"最近 N 条"实际取到的是任意（通常最早的）N 条
            if (filter.MaxCount.HasValue)
                q = q.Take(filter.MaxCount.Value);
            var entities = await q.ToListAsync();
            return entities.Select(MapToRecord).ToList();
        }

        /// <summary>
        /// 初始化实例
        /// </summary>
        public async Task<IReadOnlyList<TData>> QueryDataAsync<TData>(ProductionQueryFilter filter)
            where TData : class
        {
            var records = await QueryAsync(filter);
            var results = new List<TData>(records.Count);
            foreach (var r in records)
            {
                var obj = r.Deserialize<TData>();
                if (obj != null) results.Add(obj);
            }
            return results;
        }

        private IQueryable<ProductionDataEntity> BuildQuery(
            ProductionDbContext ctx, ProductionQueryFilter filter)
        {
            var q = ctx.ProductionData.AsNoTracking().AsQueryable();

            if (filter.StartTime.HasValue)
                q = q.Where(x => x.RecordTime >= filter.StartTime.Value);
            if (filter.EndTime.HasValue)
                q = q.Where(x => x.RecordTime <= filter.EndTime.Value);
            if (!string.IsNullOrEmpty(filter.RecordType))
                q = q.Where(x => x.RecordType == filter.RecordType);
            if (!string.IsNullOrEmpty(filter.Keyword))
                q = q.Where(x => x.JsonValue.Contains(filter.Keyword));
            // MaxCount 由调用方在排序之后应用

            return q;
        }

        // ══════════════════════════════════════════════════════
        //  导出
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// ExportToCsvAsync异步操作
        /// </summary>
        public async Task ExportToCsvAsync(ProductionQueryFilter filter, string filePath)
        {
            var records = await QueryAsync(filter);
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            await using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
            // 标题行
            await writer.WriteLineAsync(
                "ID,RecordType,RecordTime,TypeFullName,JsonValue,CreateTime");

            foreach (var r in records)
            {
                await writer.WriteLineAsync(string.Join(",",
                    EscapeCsv(r.Id),
                    EscapeCsv(r.RecordType),
                    r.RecordTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    EscapeCsv(r.TypeFullName),
                    EscapeCsv(r.JsonValue),
                    r.CreateTime.ToString("yyyy-MM-dd HH:mm:ss")));
            }
        }

        /// <summary>
        /// ExportToExcelAsync异步操作
        /// </summary>
        public async Task ExportToExcelAsync(ProductionQueryFilter filter, string filePath)
        {
            var records = await QueryAsync(filter);
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            await Task.Run(() =>
            {
                IWorkbook workbook = new XSSFWorkbook();
                ISheet sheet = workbook.CreateSheet("生产数据");

                // 标题行样式
                var headerStyle = workbook.CreateCellStyle();
                var headerFont = workbook.CreateFont();
                headerFont.IsBold = true;
                headerStyle.SetFont(headerFont);

                string[] headers =
                [
                    "ID", "记录类型", "采集时间", "数据类型", "JSON数据", "创建时间"
                ];
                var headerRow = sheet.CreateRow(0);
                for (int i = 0; i < headers.Length; i++)
                {
                    var cell = headerRow.CreateCell(i);
                    cell.SetCellValue(headers[i]);
                    cell.CellStyle = headerStyle;
                }

                // 数据行
                int rowIdx = 1;
                foreach (var r in records)
                {
                    var row = sheet.CreateRow(rowIdx++);
                    row.CreateCell(0).SetCellValue(r.Id);
                    row.CreateCell(1).SetCellValue(r.RecordType ?? "");
                    row.CreateCell(2).SetCellValue(r.RecordTime.ToString("yyyy-MM-dd HH:mm:ss"));
                    row.CreateCell(3).SetCellValue(r.TypeFullName ?? "");
                    var json = r.JsonValue ?? string.Empty;
                    row.CreateCell(4).SetCellValue(json.Length > ExcelCellMaxLength
                        ? json[..(ExcelCellMaxLength - 20)] + "…（超长已截断，完整内容请导出 CSV）"
                        : json);
                    row.CreateCell(5).SetCellValue(r.CreateTime.ToString("yyyy-MM-dd HH:mm:ss"));
                }

                // 自动列宽（最多 255 字符宽）
                for (int i = 0; i < headers.Length; i++)
                    sheet.AutoSizeColumn(i);

                using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
                workbook.Write(fs);
            });
        }

        // ══════════════════════════════════════════════════════
        //  维护
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// PurgeOldDataAsync异步操作
        /// </summary>
        public async Task PurgeOldDataAsync(int retentionDays = 90)
        {
            var cutoff = DateTime.Now.AddDays(-retentionDays);
            await using var ctx = new ProductionDbContext(_dbOptions);
            // ExecuteDeleteAsync 直接生成 DELETE WHERE，无需加载实体到内存（原 ToListAsync + RemoveRange 在大数据量下 OOM/慢）。
            await ctx.ProductionData
                .Where(x => x.RecordTime < cutoff)
                .ExecuteDeleteAsync();
        }

        // ══════════════════════════════════════════════════════
        //  私有辅助
        // ══════════════════════════════════════════════════════

        private static ProductionRecord MapToRecord(ProductionDataEntity e) => new()
        {
            Id = e.ID,
            JsonValue = e.JsonValue,
            TypeFullName = e.TypeFullName,
            RecordType = e.RecordType,
            RecordTime = e.RecordTime,
            CreateTime = e.CreateTime
        };

        private static string EscapeCsv(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
                return $"\"{value.Replace("\"", "\"\"")}\"";
            return value;
        }

        // ══════════════════════════════════════════════════════
        //  Dispose
        // ══════════════════════════════════════════════════════

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _writeChannel.Writer.TryComplete();
            // 先等待消费循环排空（不取消，让 ReadAllAsync 自然结束），
            // 排空超时后再 Cancel 强制回收资源——避免 Cancel 抢先打断排空导致关机丢生产数据。
            try { _consumerTask?.Wait(TimeSpan.FromSeconds(5)); } catch { }
            _cts.Cancel();
            _writeContext?.Dispose();
            _cts.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// 异步释放：用 WaitAsync 替换同步 Dispose 的 .Wait(5s) 阻塞（消除关机路径的线程池线程占用）。
        /// Window_Closing 退出路径应优先调用本方法，让生产数据排空后再退出。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _writeChannel.Writer.TryComplete();

            try
            {
                // WaitAsync 超时抛 TimeoutException（不同于 Wait 的静默超时），捕获并告警。
                if (_consumerTask != null)
                    await _consumerTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                // 排空超时——生产数据可能在关机时部分丢失。
                // 本服务先于 LogService 释放（退出链顺序 Alarm→Production→Log），此刻日志队列仍可用，
                // 告警会随 LogService 排空落盘，为"关机丢数据"留下证据。
                Logging.LogService.Instance?.Warn(
                    "[ProductionDataService] DisposeAsync 超时：生产数据队列未在 5s 内排空，可能部分丢失", LogCategories.Database);
            }
            catch (Exception ex)
            {
                // 消费循环自身异常兜底，不得阻断退出链
                Logging.LogService.Instance?.Warn(
                    $"[ProductionDataService] DisposeAsync 等待消费循环时异常: {ex.Message}", LogCategories.Database);
            }

            _cts.Cancel();
            _writeContext?.Dispose();
            _cts.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }
    }
}
