using Microsoft.Win32;
using PF.Core.Entities.SecsGem.Command;
using PF.Core.Entities.SecsGem.Params;
using PF.Core.Entities.SecsGem.Params.FormulaParam;
using PF.Core.Entities.SecsGem.Params.ValidateParam;
using PF.Core.Enums;
using PF.Core.Interfaces.SecsGem;
using PF.Core.Interfaces.Data;
using PF.Core.Interfaces.SecsGem.DataBase;
using PF.Core.Interfaces.SecsGem.Params;
using PF.Infrastructure.SecsGem.Tools;
using PF.Modules.SecsGem.ViewModels.Models;
using PF.Modules.SecsGem.ViewModels.Models.RowViewModel;
using PF.SecsGem.DataBase.Entities.Command;
using PF.SecsGem.DataBase.Entities.System;
using PF.SecsGem.DataBase.Entities.Variable;
using Prism.Commands;
using Prism.Mvvm;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace PF.Modules.SecsGem.ViewModels.SubViewModels
{
    /// <summary>
    /// 负责右侧系统参数、VID/CEID/ReportID/CommandID 的加载、增删改查以及数据库持久化。
    /// </summary>
    public class SecsParameterViewModel : BindableBase
    {
        private readonly ISecsGemManager _manager;
        private readonly ISecsGemDataBase _db;
        private readonly SecsLogViewModel _log;
        private readonly Func<Task> _reloadCommandTrees;

        private int _selectedParamIndex;

        /// <summary>消息服务（本类继承 BindableBase，不经 ViewModelBase 注入，按需从容器解析）</summary>
        private static PF.UI.Infrastructure.Dialog.Basic.IMessageService MessageService =>
            ContainerLocator.Container.Resolve<PF.UI.Infrastructure.Dialog.Basic.IMessageService>();

        /// <summary>初始化实例</summary>
        public SecsParameterViewModel(
            ISecsGemManager manager,
            ISecsGemDataBase db,
            SecsLogViewModel log,
            Func<Task> reloadCommandTrees)
        {
            _manager = manager;
            _db = db;
            _log = log;
            _reloadCommandTrees = reloadCommandTrees;

            ParamRows = new ObservableCollection<ParamRowViewModel>();
            VidRows = new ObservableCollection<VidRowViewModel>();
            CeidRows = new ObservableCollection<CeidRowViewModel>();
            ReportIdRows = new ObservableCollection<ReportIdRowViewModel>();
            CommandIdRows = new ObservableCollection<CommandIdRowViewModel>();

            DbSystemRows = new ObservableCollection<ParamRowViewModel>();
            DbCommandIdRows = new ObservableCollection<CommandIdRowViewModel>();
            DbCeidRows = new ObservableCollection<CeidRowViewModel>();
            DbReportIdRows = new ObservableCollection<ReportIdRowViewModel>();
            DbVidRows = new ObservableCollection<VidRowViewModel>();
            DbIncentiveRows = new ObservableCollection<ParamRowViewModel>();
            DbResponseRows = new ObservableCollection<ParamRowViewModel>();

            ImportParamsCommand = new DelegateCommand(async () => await ExecuteImportParamsAsync());
            ExportParamsCommand = new DelegateCommand(async () => await ExecuteExportParamsAsync());
            SaveParamCommand = new DelegateCommand(async () => await ExecuteSaveParamAsync());
            ImportSystemParamCommand = new DelegateCommand(async () => await ExecuteImportSystemParamToDbAsync());
            ImportValidateParamCommand = new DelegateCommand(async () => await ExecuteImportValidateParamToDbAsync());
            ImportFormulaParamCommand = new DelegateCommand(async () => await ExecuteImportFormulaParamToDbAsync());
            RefreshDbViewCommand = new DelegateCommand(async () => await ExecuteRefreshDbViewAsync());

            // 服务下发链路配置后刷新系统参数显示；页面一直存活，订阅不用退
            if (_manager.SecsGemClient != null)
            {
                _manager.SecsGemClient.LinkConfigReceived += (_, _) => { if (_selectedParamIndex == 0) LoadParamRows(0); };
                _manager.SecsGemClient.ServiceHandshakeChanged += (_, _) => { if (_selectedParamIndex == 0) LoadParamRows(0); };
            }

            AddVidCommand = new DelegateCommand(() => VidRows.Add(new VidRowViewModel { Description = "新VID", DataType = "U4", Value = "0", Comment = string.Empty }));
            DeleteVidCommand = new DelegateCommand(() => { if (SelectedVidRow != null) VidRows.Remove(SelectedVidRow); });
            AddCeidCommand = new DelegateCommand(() => CeidRows.Add(new CeidRowViewModel { Description = "新CEID", LinkReportIDs = string.Empty, Comment = string.Empty }));
            DeleteCeidCommand = new DelegateCommand(() => { if (SelectedCeidRow != null) CeidRows.Remove(SelectedCeidRow); });
            AddReportIdCommand = new DelegateCommand(() => ReportIdRows.Add(new ReportIdRowViewModel { Description = "新ReportID", LinkVIDs = string.Empty, Comment = string.Empty }));
            DeleteReportIdCommand = new DelegateCommand(() => { if (SelectedReportIdRow != null) ReportIdRows.Remove(SelectedReportIdRow); });
            AddCommandIdCommand = new DelegateCommand(() => CommandIdRows.Add(new CommandIdRowViewModel { Description = "新CommandID", RCMD = string.Empty, LinkVIDs = string.Empty, Comment = string.Empty }));
            DeleteCommandIdCommand = new DelegateCommand(() => { if (SelectedCommandIdRow != null) CommandIdRows.Remove(SelectedCommandIdRow); });
        }

        // ── 参数 Tab 索引 ──────────────────────────────────────────────────────

        private int _selectedParamTabIndex;
        /// <summary>获取或设置选中的参数标签页索引</summary>
        public int SelectedParamTabIndex
        {
            get => _selectedParamTabIndex;
            set
            {
                SetProperty(ref _selectedParamTabIndex, value);
                _selectedParamIndex = value == 0 ? 0 : 1;
                LoadParamRows(_selectedParamIndex);
            }
        }

        // ── 系统参数行集合 ─────────────────────────────────────────────────────
        /// <summary>获取系统参数行集合</summary>
        public ObservableCollection<ParamRowViewModel> ParamRows { get; }

        // ── 分类参数集合 ───────────────────────────────────────────────────────
        /// <summary>获取VID行集合</summary>
        public ObservableCollection<VidRowViewModel> VidRows { get; }
        /// <summary>获取CEID行集合</summary>
        public ObservableCollection<CeidRowViewModel> CeidRows { get; }
        /// <summary>获取报告ID行集合</summary>
        public ObservableCollection<ReportIdRowViewModel> ReportIdRows { get; }
        /// <summary>获取命令ID行集合</summary>
        public ObservableCollection<CommandIdRowViewModel> CommandIdRows { get; }

        private VidRowViewModel _selectedVidRow;
        /// <summary>获取或设置选中的VID行</summary>
        public VidRowViewModel SelectedVidRow { get => _selectedVidRow; set => SetProperty(ref _selectedVidRow, value); }

        private CeidRowViewModel _selectedCeidRow;
        /// <summary>获取或设置选中的CEID行</summary>
        public CeidRowViewModel SelectedCeidRow { get => _selectedCeidRow; set => SetProperty(ref _selectedCeidRow, value); }

        private ReportIdRowViewModel _selectedReportIdRow;
        /// <summary>获取或设置选中的报告ID行</summary>
        public ReportIdRowViewModel SelectedReportIdRow { get => _selectedReportIdRow; set => SetProperty(ref _selectedReportIdRow, value); }

        private CommandIdRowViewModel _selectedCommandIdRow;
        /// <summary>获取或设置选中的命令ID行</summary>
        public CommandIdRowViewModel SelectedCommandIdRow { get => _selectedCommandIdRow; set => SetProperty(ref _selectedCommandIdRow, value); }

        // ── 数据库镜像集合 ─────────────────────────────────────────────────────
        /// <summary>获取数据库系统参数行集合</summary>
        public ObservableCollection<ParamRowViewModel> DbSystemRows { get; }
        /// <summary>获取数据库命令ID行集合</summary>
        public ObservableCollection<CommandIdRowViewModel> DbCommandIdRows { get; }
        /// <summary>获取数据库CEID行集合</summary>
        public ObservableCollection<CeidRowViewModel> DbCeidRows { get; }
        /// <summary>获取数据库报告ID行集合</summary>
        public ObservableCollection<ReportIdRowViewModel> DbReportIdRows { get; }
        /// <summary>获取数据库VID行集合</summary>
        public ObservableCollection<VidRowViewModel> DbVidRows { get; }
        /// <summary>获取数据库主动命令行集合</summary>
        public ObservableCollection<ParamRowViewModel> DbIncentiveRows { get; }
        /// <summary>获取数据库应答命令行集合</summary>
        public ObservableCollection<ParamRowViewModel> DbResponseRows { get; }

        // ── 命令 ───────────────────────────────────────────────────────────────
        /// <summary>导入参数命令</summary>
        public DelegateCommand ImportParamsCommand { get; }
        /// <summary>导出参数命令</summary>
        public DelegateCommand ExportParamsCommand { get; }
        /// <summary>保存参数命令</summary>
        public DelegateCommand SaveParamCommand { get; }
        /// <summary>导入系统参数命令</summary>
        public DelegateCommand ImportSystemParamCommand { get; }
        /// <summary>导入变量参数命令</summary>
        public DelegateCommand ImportValidateParamCommand { get; }
        /// <summary>导入配方参数命令</summary>
        public DelegateCommand ImportFormulaParamCommand { get; }
        /// <summary>刷新数据库视图命令</summary>
        public DelegateCommand RefreshDbViewCommand { get; }
        /// <summary>添加VID命令</summary>
        public DelegateCommand AddVidCommand { get; }
        /// <summary>删除VID命令</summary>
        public DelegateCommand DeleteVidCommand { get; }
        /// <summary>添加CEID命令</summary>
        public DelegateCommand AddCeidCommand { get; }
        /// <summary>删除CEID命令</summary>
        public DelegateCommand DeleteCeidCommand { get; }
        /// <summary>添加报告ID命令</summary>
        public DelegateCommand AddReportIdCommand { get; }
        /// <summary>删除报告ID命令</summary>
        public DelegateCommand DeleteReportIdCommand { get; }
        /// <summary>添加命令ID命令</summary>
        public DelegateCommand AddCommandIdCommand { get; }
        /// <summary>删除命令ID命令</summary>
        public DelegateCommand DeleteCommandIdCommand { get; }

        // ── 参数行加载（供主 VM 在导航时调用）─────────────────────────────────

        /// <summary>加载参数行</summary>
        public void LoadParamRows(int index)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ParamRows.Clear();
                try
                {
                    switch (index)
                    {
                        case 0: LoadSystemParamRows(); break;
                        case 1: LoadValidateParamRows(); break;
                        case 2: LoadFormulaParamRows(); break;
                    }
                }
                catch (Exception ex)
                {
                    ParamRows.Add(new ParamRowViewModel
                    {
                        Name = "错误",
                        Value = ex.Message,
                        DataType = "-",
                        Description = "加载参数失败"
                    });
                }

                var cfg = _manager.ParamsManager.GetParamOrDefault<ValidateConfiguration>(ParamType.Validate, null);
                LoadVidRows(cfg);
                LoadCeidRows(cfg);
                LoadReportIdRows(cfg);
                LoadCommandIdRows(cfg);
            });
        }

        // ── 私有行加载辅助 ─────────────────────────────────────────────────────

        private void LoadSystemParamRows()
        {
            var sys = _manager.ParamsManager.GetParamOrDefault<SecsGemSystemParam>(ParamType.System, null);
            if (sys == null)
            {
                ParamRows.Add(new ParamRowViewModel { Name = "提示", Value = SystemParamsManagedByService ? "系统参数为空，等待 SECS 服务下发" : "系统参数为空，请先初始化或导入", DataType = "-", Description = "" });
                return;
            }
            if (SystemParamsManagedByService)
                ParamRows.Add(new ParamRowViewModel { Name = "提示", Value = ManagedHint, DataType = "-", Description = "只读" });
            ParamRows.Add(new ParamRowViewModel { Name = "ServiceName", Value = sys.ServiceName, DataType = "String", Description = "服务名称" });
            ParamRows.Add(new ParamRowViewModel { Name = "IPAddress", Value = sys.IPAddress, DataType = "String", Description = "连接 IP 地址" });
            ParamRows.Add(new ParamRowViewModel { Name = "Port", Value = sys.Port.ToString(), DataType = "Int", Description = "端口号" });
            ParamRows.Add(new ParamRowViewModel { Name = "DeviceID", Value = sys.DeviceID, DataType = "String", Description = "设备 ID" });
            ParamRows.Add(new ParamRowViewModel { Name = "MDLN", Value = sys.MDLN, DataType = "String", Description = "设备型号" });
            ParamRows.Add(new ParamRowViewModel { Name = "SOFTREV", Value = sys.SOFTREV, DataType = "String", Description = "软件版本" });
            ParamRows.Add(new ParamRowViewModel { Name = "AutoStart", Value = sys.AutoStart.ToString(), DataType = "Bool", Description = "自动启动" });
            ParamRows.Add(new ParamRowViewModel { Name = "T3 (ms)", Value = sys.T3.ToString(), DataType = "Int", Description = "回复等待超时" });
            ParamRows.Add(new ParamRowViewModel { Name = "T5 (ms)", Value = sys.T5.ToString(), DataType = "Int", Description = "连接超时" });
            ParamRows.Add(new ParamRowViewModel { Name = "T6 (ms)", Value = sys.T6.ToString(), DataType = "Int", Description = "控制消息超时" });
            ParamRows.Add(new ParamRowViewModel { Name = "T7 (ms)", Value = sys.T7.ToString(), DataType = "Int", Description = "未连接超时" });
            ParamRows.Add(new ParamRowViewModel { Name = "T8 (ms)", Value = sys.T8.ToString(), DataType = "Int", Description = "网络字节超时" });
            ParamRows.Add(new ParamRowViewModel { Name = "BeatInterval (ms)", Value = sys.BeatInterval.ToString(), DataType = "Int", Description = "心跳间隔" });
        }

        private void LoadValidateParamRows()
        {
            var cfg = _manager.ParamsManager.GetParamOrDefault<ValidateConfiguration>(ParamType.Validate, null);
            if (cfg == null)
            {
                ParamRows.Add(new ParamRowViewModel { Name = "提示", Value = "Validate 参数为空，请先导入", DataType = "-", Description = "" });
                return;
            }
            foreach (var vid in cfg.VIDS?.Values ?? Enumerable.Empty<VID>())
                ParamRows.Add(new ParamRowViewModel { Name = $"VID:{vid.ID} {vid.Description}", Value = vid.Value?.ToString() ?? string.Empty, DataType = vid.DataType.ToString(), Description = vid.Comment ?? string.Empty });
            foreach (var ceid in cfg.CEIDS?.Values ?? Enumerable.Empty<CEID>())
                ParamRows.Add(new ParamRowViewModel { Name = $"CEID:{ceid.ID} {ceid.Description}", Value = ceid.Key ?? string.Empty, DataType = "CEID", Description = ceid.Comment ?? string.Empty });
        }

        private void LoadFormulaParamRows()
        {
            var formula = _manager.CommandManager.FormulaConfiguration;
            if (formula == null)
            {
                ParamRows.Add(new ParamRowViewModel { Name = "提示", Value = "Formula 参数为空", DataType = "-", Description = "" });
                return;
            }
            foreach (var kvp in formula.IncentiveCommandDictionary ?? new ConcurrentDictionary<string, SFCommand>())
                ParamRows.Add(new ParamRowViewModel { Name = kvp.Key, Value = kvp.Value.Name, DataType = "Incentive", Description = $"S{kvp.Value.Stream}F{kvp.Value.Function}" });
            foreach (var kvp in formula.ResponseCommandDictionary ?? new ConcurrentDictionary<string, SFCommand>())
                ParamRows.Add(new ParamRowViewModel { Name = kvp.Key, Value = kvp.Value.Name, DataType = "Response", Description = $"S{kvp.Value.Stream}F{kvp.Value.Function}" });
        }

        private void LoadVidRows(ValidateConfiguration cfg)
        {
            VidRows.Clear();
            if (cfg == null) return;
            foreach (var vid in cfg.VIDS?.Values ?? Enumerable.Empty<VID>())
                VidRows.Add(new VidRowViewModel { Code = vid.ID, Description = vid.Description, DataType = vid.DataType.ToString(), Value = vid.Value?.ToString() ?? string.Empty, Comment = vid.Comment ?? string.Empty });
        }

        private void LoadCeidRows(ValidateConfiguration cfg)
        {
            CeidRows.Clear();
            if (cfg == null) return;
            foreach (var ceid in cfg.CEIDS?.Values ?? Enumerable.Empty<CEID>())
                CeidRows.Add(new CeidRowViewModel { Code = ceid.ID, Description = ceid.Description, LinkReportIDs = string.Join(", ", ceid.LinkReportID), Comment = ceid.Comment ?? string.Empty });
        }

        private void LoadReportIdRows(ValidateConfiguration cfg)
        {
            ReportIdRows.Clear();
            if (cfg == null) return;
            foreach (var report in cfg.ReportIDS?.Values ?? Enumerable.Empty<ReportID>())
                ReportIdRows.Add(new ReportIdRowViewModel { Code = report.ID, Description = report.Description, LinkVIDs = string.Join(", ", report.LinkVID), Comment = report.Comment ?? string.Empty });
        }

        private void LoadCommandIdRows(ValidateConfiguration cfg)
        {
            CommandIdRows.Clear();
            if (cfg == null) return;
            foreach (var cmd in cfg.CommandIDS?.Values ?? Enumerable.Empty<CommandID>())
                CommandIdRows.Add(new CommandIdRowViewModel { Code = cmd.ID, Description = cmd.Description, RCMD = cmd.RCMD ?? string.Empty, LinkVIDs = string.Join(", ", cmd.LinkVID), Comment = cmd.Comment ?? string.Empty });
        }

        private void ApplySystemParamEdits()
        {
            var sys = _manager.ParamsManager.GetParamOrDefault<SecsGemSystemParam>(ParamType.System, null);
            if (sys == null) return;
            foreach (var row in ParamRows)
            {
                try
                {
                    switch (row.Name)
                    {
                        case "IPAddress": sys.IPAddress = row.Value; break;
                        case "Port": if (int.TryParse(row.Value, out int port)) sys.Port = port; break;
                        case "DeviceID": sys.DeviceID = row.Value; break;
                        case "MDLN": sys.MDLN = row.Value; break;
                        case "SOFTREV": sys.SOFTREV = row.Value; break;
                        case "ServiceName": sys.ServiceName = row.Value; break;
                        case "AutoStart": if (bool.TryParse(row.Value, out bool ab)) sys.AutoStart = ab; break;
                        case "T3 (ms)": if (int.TryParse(row.Value, out int t3)) sys.T3 = t3; break;
                        case "T5 (ms)": if (int.TryParse(row.Value, out int t5)) sys.T5 = t5; break;
                        case "T6 (ms)": if (int.TryParse(row.Value, out int t6)) sys.T6 = t6; break;
                        case "T7 (ms)": if (int.TryParse(row.Value, out int t7)) sys.T7 = t7; break;
                        case "T8 (ms)": if (int.TryParse(row.Value, out int t8)) sys.T8 = t8; break;
                        case "BeatInterval (ms)": if (int.TryParse(row.Value, out int bi)) sys.BeatInterval = bi; break;
                    }
                }
                catch { /* 单字段解析失败不影响其他字段 */ }
            }
        }

        private void SyncValidateRowsToConfig()
        {
            var cfg = _manager.ParamsManager.GetParamOrDefault<ValidateConfiguration>(ParamType.Validate, null);
            if (cfg == null) return;

            cfg.VIDS = new ConcurrentDictionary<string, VID>(
                VidRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.Description))
                    .Select(r =>
                    {
                        var dt = Enum.TryParse<DataType>(r.DataType, out var parsed) ? parsed : DataType.U4;
                        var vid = new VID(r.Code, r.Description, dt) { Comment = r.Comment ?? string.Empty };
                        if (!string.IsNullOrWhiteSpace(r.Value)) vid.SetValue(r.Value);
                        return vid;
                    })
                    .ToDictionary(v => v.Description));

            cfg.CEIDS = new ConcurrentDictionary<string, CEID>(
                CeidRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.Description))
                    .Select(r =>
                    {
                        var links = (r.LinkReportIDs ?? string.Empty)
                            .Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => uint.TryParse(s.Trim(), out var n) ? n : 0u)
                            .Where(n => n > 0).ToArray();
                        return new CEID(r.Code, r.Description, links) { Comment = r.Comment ?? string.Empty };
                    })
                    .ToDictionary(c => c.Description));

            cfg.ReportIDS = new ConcurrentDictionary<string, ReportID>(
                ReportIdRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.Description))
                    .Select(r =>
                    {
                        var links = (r.LinkVIDs ?? string.Empty)
                            .Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => uint.TryParse(s.Trim(), out var n) ? n : 0u)
                            .Where(n => n > 0).ToArray();
                        return new ReportID(r.Code, r.Description, links) { Comment = r.Comment ?? string.Empty };
                    })
                    .ToDictionary(r => r.Description));

            cfg.CommandIDS = new ConcurrentDictionary<string, CommandID>(
                CommandIdRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.Description))
                    .Select(r =>
                    {
                        var links = (r.LinkVIDs ?? string.Empty)
                            .Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => uint.TryParse(s.Trim(), out var n) ? n : 0u)
                            .Where(n => n > 0).ToArray();
                        return new CommandID(r.Code, r.Description, links, r.RCMD ?? string.Empty, r.Description)
                        { Comment = r.Comment ?? string.Empty };
                    })
                    .ToDictionary(c => c.Description));
        }

        // ── 命令实现：参数导入/导出/保存 ──────────────────────────────────────

        private async Task ExecuteImportParamsAsync()
        {
            var dlg = new OpenFileDialog { Title = "导入参数配置 (Excel)", Filter = "Excel 文件 (*.xlsx;*.xls)|*.xlsx;*.xls" };
            if (dlg.ShowDialog() != true) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "导入变量参数")) return;
            try
            {
                // 合并到现有配置的副本上，读取成功后再整体替换（见 SecsConfigSafety.LoadValidateStagedAsync）
                var current = _manager.ParamsManager.GetParamOrDefault<ValidateConfiguration>(ParamType.Validate, null);
                var validateConfig = await SecsConfigSafety.LoadValidateStagedAsync(dlg.FileName, current);
                if (validateConfig == null)
                {
                    MessageService.ShowMessage("读取 Excel 失败，现有变量配置未做任何修改。详见日志。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _manager.ParamsManager.SetParam(ParamType.Validate, validateConfig);
                bool saved = await SaveValidateToDbAsync(validateConfig);
                LoadParamRows(_selectedParamIndex);
                ReportPersistResult(saved, $"参数导入完成: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"参数导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteExportParamsAsync()
        {
            var dlg = new SaveFileDialog { Title = "导出参数配置 (Excel)", Filter = "Excel 文件 (*.xlsx)|*.xlsx", FileName = $"SecsGemParams_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var paramType = _selectedParamIndex switch { 1 => ParamType.Validate, 2 => ParamType.Formula, _ => ParamType.System };
                if (paramType == ParamType.Validate)
                {
                    var cfg = _manager.ParamsManager.GetParamOrDefault<ValidateConfiguration>(ParamType.Validate, null);
                    if (cfg != null) await Task.Run(() => NPOIHelper.SaveValidate(dlg.FileName, cfg));
                }
                else if (paramType == ParamType.Formula)
                {
                    await _manager.CommandManager.SaveAllCommandsToExcelAsync();
                }
                _log.Append(null, $"参数导出完成: {dlg.FileName}", isSystem: true);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"参数导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 系统参数（链路配置）是否由本机 SECS 服务管理（设计稿 §9）。为 true 时服务在主程序每次接入时下发并覆盖本地 SystemConfigs，
        /// 本地修改会被冲掉，因此这里的保存 / 导入一律拦下；旧版服务仍按原方式由本页维护。
        /// </summary>
        private bool SystemParamsManagedByService => _manager.SecsGemClient?.LinkConfigManagedByService == true;

        private const string ManagedHint = "由 SECS 服务管理，请在 PF SecsGem 托盘「管理界面 → 链路配置」中修改";

        private bool BlockIfManagedByService()
        {
            if (!SystemParamsManagedByService) return false;
            MessageService.ShowMessage($"系统参数（Host 地址、端口、DeviceID、超时、MDLN / SOFTREV）{ManagedHint}。\n\n服务会在主程序每次接入时下发配置，在这里修改会被覆盖。",
                "系统参数只读", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        private async Task ExecuteSaveParamAsync()
        {
            var paramType = _selectedParamIndex switch { 1 => ParamType.Validate, 2 => ParamType.Formula, _ => ParamType.System };
            if (paramType == ParamType.System && BlockIfManagedByService()) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, $"保存 SECS/GEM 参数（{paramType}）")) return;
            try
            {
                bool saved = true;
                if (paramType == ParamType.System)
                {
                    ApplySystemParamEdits();
                    _manager.ParamsManager.SaveParam(paramType);
                    var sys = _manager.ParamsManager.GetParamOrDefault<SecsGemSystemParam>(ParamType.System, null);
                    if (sys != null) saved = await SaveSystemToDbAsync(sys);
                }
                else if (paramType == ParamType.Validate)
                {
                    SyncValidateRowsToConfig();
                    var cfg = _manager.ParamsManager.GetParamOrDefault<ValidateConfiguration>(ParamType.Validate, null);
                    if (cfg != null) saved = await SaveValidateToDbAsync(cfg);
                }
                else if (paramType == ParamType.Formula)
                {
                    _manager.ParamsManager.SaveParam(paramType);
                    saved = await SaveFormulaToDbAsync();
                }
                ReportPersistResult(saved, $"参数已保存 ({paramType})");
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"保存参数失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ── 命令实现：数据库导入操作 ───────────────────────────────────────────

        private async Task ExecuteImportSystemParamToDbAsync()
        {
            if (BlockIfManagedByService()) return;
            var dlg = new OpenFileDialog { Title = "导入系统参数 (JSON)", Filter = "JSON 文件 (*.json)|*.json" };
            if (dlg.ShowDialog() != true) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "导入系统参数（Host 地址、端口、DeviceID）")) return;
            try
            {
                var param = new SecsGemSystemParam();
                var resoult = (await param.Load(dlg.FileName));
                if (resoult.res)
                {
                    _manager.ParamsManager.SetParam(ParamType.System, param);
                    bool saved = await SaveSystemToDbAsync(param);
                    await ExecuteRefreshDbViewAsync();
                    ReportPersistResult(saved, $"系统参数导入完成: {dlg.FileName}");
                }
                else
                {
                    // 此前导入失败时把 new 出来的默认参数当成导入结果写进内存和数据库：
                    // 选错一个文件，Host IP、端口、DeviceID 等现场配置全部被冲成默认值，与 Host 断联。
                    // 失败就什么都不改。
                    _log.Append(null, $"系统参数导入失败，现有配置未改动: {resoult.errmessage}", isSystem: true);
                    MessageService.ShowMessage($"系统参数导入失败，现有配置未做任何修改：\n{resoult.errmessage}", "导入失败",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteImportValidateParamToDbAsync()
        {
            var dlg = new OpenFileDialog { Title = "导入变量参数 (Excel)", Filter = "Excel 文件 (*.xlsx;*.xls)|*.xlsx;*.xls" };
            if (dlg.ShowDialog() != true) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "整表替换变量参数（VID/CEID/ReportID/CommandID）")) return;
            try
            {
                // 整表替换：基于空配置加载；此前不检查读取结果，读失败也把空/半截配置写进内存和数据库
                var cfg = await SecsConfigSafety.LoadValidateStagedAsync(dlg.FileName, baseConfig: null);
                if (cfg == null)
                {
                    MessageService.ShowMessage("读取 Excel 失败，现有变量配置未做任何修改。详见日志。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _manager.ParamsManager.SetParam(ParamType.Validate, cfg);
                bool saved = await SaveValidateToDbAsync(cfg);
                LoadParamRows(_selectedParamIndex);
                await ExecuteRefreshDbViewAsync();
                ReportPersistResult(saved, $"变量参数导入完成: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteImportFormulaParamToDbAsync()
        {
            var dlg = new OpenFileDialog { Title = "导入配方参数 (Excel)", Filter = "Excel 文件 (*.xlsx;*.xls)|*.xlsx;*.xls" };
            if (dlg.ShowDialog() != true) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "整表替换配方命令")) return;
            try
            {
                // 先读进新字典，两类都读取成功才换入（见 SecsConfigSafety.LoadFormulaStagedAsync）
                var staged = await SecsConfigSafety.LoadFormulaStagedAsync(dlg.FileName);
                if (staged == null)
                {
                    MessageService.ShowMessage("读取 Excel 失败（需包含 IncentiveCommands 与 ResponseCommands 两个工作表），现有命令未做任何修改。详见日志。",
                        "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await SecsConfigSafety.ApplyFormulaAsync(_manager, staged.Value.Incentive, staged.Value.Response);
                bool saved = await SaveFormulaToDbAsync();
                await _reloadCommandTrees();
                await ExecuteRefreshDbViewAsync();
                ReportPersistResult(saved, $"配方参数导入完成: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>刷新数据库视图</summary>
        public async Task ExecuteRefreshDbViewAsync()
        {
            try
            {
                using var scope = _db.BeginScope();
                // DbSystemRows: 1-to-many expansion — handled manually
                var sysEntities = await scope.GetRepository<SecsGemSystemEntity>(SecsDbSet.SystemConfigs).GetAllAsync();
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    DbSystemRows.Clear();
                    foreach (var e in sysEntities)
                    {
                        var p = e.ToParam();
                        DbSystemRows.Add(new ParamRowViewModel { Name = "ServiceName", Value = p.ServiceName, DataType = "String", Description = "服务名称" });
                        DbSystemRows.Add(new ParamRowViewModel { Name = "IPAddress", Value = p.IPAddress, DataType = "String", Description = "IP 地址" });
                        DbSystemRows.Add(new ParamRowViewModel { Name = "Port", Value = p.Port.ToString(), DataType = "Int", Description = "端口" });
                        DbSystemRows.Add(new ParamRowViewModel { Name = "DeviceID", Value = p.DeviceID, DataType = "String", Description = "设备ID" });
                    }
                });

                await LoadEntitiesToRowsAsync<CommandIDEntity, CommandIdRowViewModel>(
                    scope, SecsDbSet.CommnadIDs, DbCommandIdRows,
                    e => { var c = e.ToCommandID(); return new CommandIdRowViewModel { Code = c.ID, Description = c.Description, RCMD = c.RCMD, LinkVIDs = string.Join(", ", c.LinkVID), Comment = c.Comment ?? string.Empty }; });

                await LoadEntitiesToRowsAsync<CEIDEntity, CeidRowViewModel>(
                    scope, SecsDbSet.CEIDs, DbCeidRows,
                    e => { var c = e.ToCEID(); return new CeidRowViewModel { Code = c.ID, Description = c.Description, LinkReportIDs = string.Join(", ", c.LinkReportID), Comment = c.Comment ?? string.Empty }; });

                await LoadEntitiesToRowsAsync<ReportIDEntity, ReportIdRowViewModel>(
                    scope, SecsDbSet.ReportIDs, DbReportIdRows,
                    e => { var r = e.ToReportID(); return new ReportIdRowViewModel { Code = r.ID, Description = r.Description, LinkVIDs = string.Join(", ", r.LinkVID), Comment = r.Comment ?? string.Empty }; });

                await LoadEntitiesToRowsAsync<VIDEntity, VidRowViewModel>(
                    scope, SecsDbSet.VIDs, DbVidRows,
                    e => { var v = e.ToVID(); return new VidRowViewModel { Code = v.ID, Description = v.Description, DataType = v.DataType.ToString(), Value = v.Value?.ToString() ?? string.Empty, Comment = v.Comment ?? string.Empty }; });

                await LoadEntitiesToRowsAsync<IncentiveEntity, ParamRowViewModel>(
                    scope, SecsDbSet.IncentiveCommands, DbIncentiveRows,
                    e => { var c = e.GetSFCommandFormIncentiveEntity(); return new ParamRowViewModel { Name = c.Key, Value = c.Name, DataType = "Incentive", Description = c.ID }; });

                await LoadEntitiesToRowsAsync<ResponseEntity, ParamRowViewModel>(
                    scope, SecsDbSet.ResponseCommands, DbResponseRows,
                    e => { var c = e.GetSFCommandFormResponseEntity(); return new ParamRowViewModel { Name = c.Key, Value = c.Name, DataType = "Response", Description = c.ID }; });
            }
            catch (Exception ex)
            {
                _log.Append(null, $"数据库视图刷新失败: {ex.Message}", isSystem: true);
            }
        }

        // ── 数据库持久化辅助 ───────────────────────────────────────────────────

        // 以下三个持久化方法返回是否写库成功。此前异常被吞掉、只在页面日志里记一行，
        // 调用方随后照常打印"参数已保存 / 导入完成"——现场以为配置已落库，SECS 服务和下次启动读到的仍是旧配置。

        private async Task<bool> SaveValidateToDbAsync(ValidateConfiguration cfg)
        {
            try
            {
                using var scope = _db.BeginScope();
                await ReplaceAllAsync<VIDEntity>(scope, SecsDbSet.VIDs, cfg.VIDS.Values.Select(v => v.ToEntity()));
                await ReplaceAllAsync<CEIDEntity>(scope, SecsDbSet.CEIDs, cfg.CEIDS.Values.Select(c => c.ToEntity()));
                await ReplaceAllAsync<ReportIDEntity>(scope, SecsDbSet.ReportIDs, cfg.ReportIDS.Values.Select(r => r.ToEntity()));
                await ReplaceAllAsync<CommandIDEntity>(scope, SecsDbSet.CommnadIDs, cfg.CommandIDS.Values.Select(c => c.ToEntity()));
                await scope.SaveChangesAsync();
                return true;
            }
            catch (Exception ex) { LogPersistFailure("Validate", ex); return false; }
        }

        private async Task<bool> SaveSystemToDbAsync(SecsGemSystemParam sys)
        {
            try
            {
                using var scope = _db.BeginScope();
                await ReplaceAllAsync<SecsGemSystemEntity>(scope, SecsDbSet.SystemConfigs, [sys.ToEntity()]);
                await scope.SaveChangesAsync();
                return true;
            }
            catch (Exception ex) { LogPersistFailure("System", ex); return false; }
        }

        private async Task<bool> SaveFormulaToDbAsync()
        {
            try
            {
                var formula = _manager.CommandManager.FormulaConfiguration;
                if (formula == null) return true;
                using var scope = _db.BeginScope();
                await ReplaceAllAsync<IncentiveEntity>(scope, SecsDbSet.IncentiveCommands,
                    formula.IncentiveCommandDictionary.Values.Select(c => c.GetIncentiveEntityFormSFCommand()));
                await ReplaceAllAsync<ResponseEntity>(scope, SecsDbSet.ResponseCommands,
                    formula.ResponseCommandDictionary.Values.Select(c => c.GetResponseEntityFormSFCommand()));
                await scope.SaveChangesAsync();
                return true;
            }
            catch (Exception ex) { LogPersistFailure("Formula", ex); return false; }
        }

        /// <summary>
        /// 记录写库失败的原因：页面日志和日志文件各一条。EF 的 DbUpdateException 外层只有"见内部异常"，
        /// 真正原因（约束、文件被锁等）在最内层，必须取出来。
        /// </summary>
        private void LogPersistFailure(string paramKind, Exception ex)
        {
            var cause = ex.GetBaseException().Message;
            _log.Append(null, $"{paramKind} 参数持久化失败: {cause}", isSystem: true);
            var container = ContainerLocator.Container;
            if (container != null && container.IsRegistered<PF.Core.Interfaces.Logging.ILogService>())
                container.Resolve<PF.Core.Interfaces.Logging.ILogService>()
                    .Error($"[SECS调试] {paramKind} 参数写入 SecsGemConfig.db 失败：{cause}", "SecsGem", ex);
        }

        /// <summary>写库成功记成功日志；失败则明确提示"已在内存生效但未写入数据库"。</summary>
        private void ReportPersistResult(bool saved, string successText)
        {
            if (saved)
            {
                _log.Append(null, successText, isSystem: true);
                return;
            }
            _log.Append(null, "⚠ 参数已在内存生效，但写入 SecsGemConfig.db 失败（原因见上一条），重启或 SECS 服务重载后会丢失", isSystem: true);
            MessageService.ShowMessage("参数已在内存生效，但写入数据库（SecsGemConfig.db）失败，重启后会丢失。\n失败原因见页面日志。",
                "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        // ── 通用 DB 操作辅助 ────────────────────────────────────────────────────

        /// <summary>清空指定 DbSet 后写入新实体（replace-all 模式，作用于给定 scope）。</summary>
        private async Task ReplaceAllAsync<TEntity>(ISecsGemDbScope scope, SecsDbSet dbSet, IEnumerable<TEntity> newEntities)
            where TEntity : class, IEntity, new()
        {
            var repo = scope.GetRepository<TEntity>(dbSet);
            await repo.RemoveRangeAsync(await repo.GetAllAsync());
            await repo.AddRangeAsync(newEntities);
        }

        /// <summary>从指定 DbSet 读取实体，映射后填入 UI 集合（Dispatcher 上执行 Clear + Add）。</summary>
        private async Task LoadEntitiesToRowsAsync<TEntity, TRow>(
            ISecsGemDbScope scope,
            SecsDbSet dbSet,
            ObservableCollection<TRow> target,
            Func<TEntity, TRow> mapper)
            where TEntity : class, IEntity, new()
        {
            var entities = await scope.GetRepository<TEntity>(dbSet).GetAllAsync();
            Application.Current?.Dispatcher.Invoke(() =>
            {
                target.Clear();
                foreach (var e in entities) target.Add(mapper(e));
            });
        }
    }
}
