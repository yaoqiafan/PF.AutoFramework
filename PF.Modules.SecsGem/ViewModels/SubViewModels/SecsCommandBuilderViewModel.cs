using Microsoft.Win32;
using PF.Core.Entities.SecsGem.Command;
using PF.Core.Entities.SecsGem.Message;
using PF.Core.Enums;
using PF.Core.Interfaces.SecsGem;
using PF.Core.Interfaces.SecsGem.Command;
using PF.Core.Interfaces.SecsGem.DataBase;
using PF.Infrastructure.SecsGem.Command.Interaction;
using PF.Infrastructure.SecsGem.Tools;
using PF.SecsGem.DataBase.Entities.Command;
using PF.SecsGem.DataBase.Entities.Variable;
using PF.UI.Infrastructure.PrismBase;
using System.Collections.ObjectModel;
using System.Windows;

namespace PF.Modules.SecsGem.ViewModels.SubViewModels
{
    /// <summary>
    /// 负责左侧命令树的加载/导入/导出，以及中间报文编辑器的所有逻辑。
    /// </summary>
    public class SecsCommandBuilderViewModel : ViewModelBase
    {
        private readonly ISecsGemManager _manager;
        private readonly ISecsGemDataBase _db;
        private readonly SecsLogViewModel _log;
        private readonly SecsConnectionViewModel _connection;

        private SFCommand _currentCommand;

        /// <summary>初始化实例</summary>
        public SecsCommandBuilderViewModel(
            ISecsGemManager manager,
            ISecsGemDataBase db,
            SecsLogViewModel log,
            SecsConnectionViewModel connection)
        {
            _manager    = manager;
            _db         = db;
            _log        = log;
            _connection = connection;

            IncentiveCommandsTree = new ObservableCollection<CommandGroupViewModel>();
            ResponseCommandsTree  = new ObservableCollection<CommandGroupViewModel>();
            CurrentMessageNodes   = new ObservableCollection<SecsNodeViewModel>();

            ImportCommandsCommand  = new DelegateCommand(async () => await ExecuteImportCommandsAsync());
            ExportCommandsCommand  = new DelegateCommand(async () => await ExecuteExportCommandsAsync());
            ReloadCommandsCommand  = new DelegateCommand(async () => await ExecuteReloadCommandsAsync());
            UpdateVariablesCommand = new DelegateCommand(ExecuteUpdateVariables);
            SaveMessageCommand     = new DelegateCommand(async () => await ExecuteSaveMessageAsync());
            AddNewCommandCommand   = new DelegateCommand(ExecuteAddNewCommand);

            SendCommand = new DelegateCommand(
                async () => await ExecuteSendAsync(),
                () => _connection.IsConnected);

            _connection.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SecsConnectionViewModel.IsConnected))
                    SendCommand.RaiseCanExecuteChanged();
            };

            SelectCommandLeafCommand = new DelegateCommand<CommandLeafViewModel>(OnCommandLeafSelected);
        }

        // ── 左侧命令树 ─────────────────────────────────────────────────────────
        /// <summary>获取主动命令树</summary>
        public ObservableCollection<CommandGroupViewModel> IncentiveCommandsTree { get; }
        /// <summary>获取应答命令树</summary>
        public ObservableCollection<CommandGroupViewModel> ResponseCommandsTree  { get; }

        // ── 中间报文编辑器 ─────────────────────────────────────────────────────

        private string _currentCommandHeader = "当前选中: (请从左侧选择命令)";
        /// <summary>获取或设置当前命令头</summary>
        public string CurrentCommandHeader
        {
            get => _currentCommandHeader;
            set => SetProperty(ref _currentCommandHeader, value);
        }

        /// <summary>获取当前消息节点集合</summary>
        public ObservableCollection<SecsNodeViewModel> CurrentMessageNodes { get; }

        private bool _waitReply = true;
        /// <summary>获取或设置是否等待回复</summary>
        public bool WaitReply
        {
            get => _waitReply;
            set => SetProperty(ref _waitReply, value);
        }

        private bool _isWBitWarningVisible;
        /// <summary>获取或设置W位警告是否可见</summary>
        public bool IsWBitWarningVisible
        {
            get => _isWBitWarningVisible;
            set => SetProperty(ref _isWBitWarningVisible, value);
        }

        // ── 命令 ───────────────────────────────────────────────────────────────
        /// <summary>导入命令命令</summary>
        public DelegateCommand ImportCommandsCommand  { get; }
        /// <summary>导出命令命令</summary>
        public DelegateCommand ExportCommandsCommand  { get; }
        /// <summary>重载命令命令</summary>
        public DelegateCommand ReloadCommandsCommand  { get; }
        /// <summary>更新变量命令</summary>
        public DelegateCommand UpdateVariablesCommand { get; }
        /// <summary>发送命令</summary>
        public DelegateCommand SendCommand            { get; }
        /// <summary>保存报文命令</summary>
        public DelegateCommand SaveMessageCommand     { get; }
        /// <summary>添加新命令命令</summary>
        public DelegateCommand AddNewCommandCommand   { get; }
        /// <summary>选择命令叶节点命令</summary>
        public DelegateCommand<CommandLeafViewModel> SelectCommandLeafCommand { get; }

        // ── 命令树加载 ─────────────────────────────────────────────────────────

        /// <summary>加载命令树</summary>
        public async Task LoadCommandTreesAsync()
        {
            try
            {

                var incentiveList = await _manager.CommandManager.IncentiveCommands.GetAllCommands();
                var responseList  = await _manager.CommandManager.ResponseCommands.GetAllCommands();

                var incentiveGroups = BuildCommandGroups(incentiveList, _manager.CommandManager.IncentiveCommands);
                var responseGroups  = BuildCommandGroups(responseList,  _manager.CommandManager.ResponseCommands);

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    IncentiveCommandsTree.Clear();
                    foreach (var g in incentiveGroups) IncentiveCommandsTree.Add(g);

                    ResponseCommandsTree.Clear();
                    foreach (var g in responseGroups) ResponseCommandsTree.Add(g);
                });
            }
            catch (Exception ex)
            {
                Application.Current?.Dispatcher.Invoke(() =>
                    _log.Append(null, $"命令树加载失败: {ex.Message}", isSystem: true));
            }
        }

        private List<CommandGroupViewModel> BuildCommandGroups(
            List<SFCommand> commands,
            ISFCommand commandStore)
        {
            return commands
                .GroupBy(c => $"S{c.Stream}F{c.Function}")
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var first = g.First();
                    var group = new CommandGroupViewModel(first.Stream, first.Function, commandStore);
                    SubscribeGroupEvents(group);
                    foreach (var cmd in g)
                    {
                        var leaf = new CommandLeafViewModel(cmd);
                        var tree = commandStore == _manager.CommandManager.IncentiveCommands
                            ? IncentiveCommandsTree : ResponseCommandsTree;
                        SubscribeLeafEvents(leaf, group, tree);
                        group.Children.Add(leaf);
                    }
                    return group;
                })
                .ToList();
        }

        // ── 命令选中与叶子事件 ─────────────────────────────────────────────────

        /// <summary>命令叶节点选中处理</summary>
        public void OnCommandLeafSelected(CommandLeafViewModel leaf)
        {
            if (leaf?.Command == null) return;
            _currentCommand      = leaf.Command;
            CurrentCommandHeader = $"当前选中: S{leaf.Stream}F{leaf.Function}  {leaf.Command.Name}";
            WaitReply            = leaf.IsRequest;

            CurrentMessageNodes.Clear();
            var msg = leaf.Command.Message;
            if (msg?.RootNode != null)
            {
                var rootVm = SecsNodeViewModel.FromNodeMessage(msg.RootNode);
                SubscribeVidEvents(rootVm);
                CurrentMessageNodes.Add(rootVm);
            }
            IsWBitWarningVisible = false;
        }

        private void SubscribeGroupEvents(CommandGroupViewModel group)
        {
            group.AddCommandFromGroupRequested += (defaultStream, defaultFunc) =>
            {
                var p = new DialogParameters();
                p.Add("DefaultStream",   defaultStream);
                p.Add("DefaultFunction", defaultFunc);
                p.Add("LockSF",         false);

                DialogService.ShowDialog("CommandEditDialog", p, result =>
                {
                    if (result.Result != ButtonResult.OK) return;
                    var stream = result.Parameters.GetValue<uint>("Stream");
                    var func   = result.Parameters.GetValue<uint>("Function");
                    var name   = result.Parameters.GetValue<string>("CommandName");
                    _ = RouteAndAddCommandAsync(stream, func, name);
                });
            };
        }

        private void SubscribeLeafEvents(
            CommandLeafViewModel leaf,
            CommandGroupViewModel parentGroup,
            ObservableCollection<CommandGroupViewModel> tree)
        {
            leaf.DeleteRequested += async vm =>
            {
                var confirm = await MessageService.ShowMessageAsync(
                    $"确定要删除命令 [{vm.Command.Name}] 吗？",
                    "警告", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (confirm != ButtonResult.Yes) return;
                if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, $"删除命令 [{vm.Command.Name}]")) return;

                var commandStore = tree == IncentiveCommandsTree
                    ? _manager.CommandManager.IncentiveCommands
                    : _manager.CommandManager.ResponseCommands;

                bool removed = await commandStore.RemoveCommand(vm.Command.ID);
                if (!removed)
                {
                    await MessageService.ShowMessageAsync(
                        $"删除命令 [{vm.Command.Name}] 失败，请稍后重试。",
                        "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                bool isIncentive = tree == IncentiveCommandsTree;
                await PersistRemoveCommandFromDbAsync(vm.Command.ID, isIncentive);

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    parentGroup.Children.Remove(vm);
                    if (parentGroup.Children.Count == 0)
                        tree.Remove(parentGroup);
                });
            };
        }

        private async Task RouteAndAddCommandAsync(uint stream, uint function, string name)
        {
            var commandStore = function % 2 == 1
                ? _manager.CommandManager.IncentiveCommands
                : _manager.CommandManager.ResponseCommands;
            var tree = function % 2 == 1
                ? IncentiveCommandsTree
                : ResponseCommandsTree;

            var newCommand = new SFCommand
            {
                Stream   = stream,
                Function = function,
                Name     = name,
                ID       = Guid.NewGuid().ToString("N")[..8],
                Message  = new SecsGemMessage
                {
                    Stream      = (int)stream,
                    Function    = (int)function,
                    WBit        = function % 2 == 1,
                    SystemBytes = new List<byte> { 0, 0, 0, 0 },
                    MessageId   = Guid.NewGuid().ToString(),
                    IsIncoming  = false,
                    RootNode    = new SecsGemNodeMessage
                    {
                        DataType = DataType.LIST,
                        Length   = 0,
                        SubNode  = new List<SecsGemNodeMessage>()
                    }
                }
            };

            bool added = await commandStore.AddCommand(newCommand);
            if (!added)
            {
                await MessageService.ShowMessageAsync(
                    "添加命令失败，该命令可能已存在。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await PersistAddCommandToDbAsync(newCommand, function % 2 == 1);

            Application.Current?.Dispatcher.Invoke(() =>
            {
                var group = tree.FirstOrDefault(g => g.Stream == stream && g.Function == function);
                if (group == null)
                {
                    group = new CommandGroupViewModel(stream, function, commandStore);
                    SubscribeGroupEvents(group);
                    tree.Add(group);
                }
                var leaf = new CommandLeafViewModel(newCommand);
                SubscribeLeafEvents(leaf, group, tree);
                group.Children.Add(leaf);
            });
        }

        // ── 命令导入/导出/重载 ─────────────────────────────────────────────────

        private async Task ExecuteImportCommandsAsync()
        {
            var dlg = new OpenFileDialog
            {
                Title  = "导入命令配置 (Excel)",
                Filter = "Excel 文件 (*.xlsx;*.xls)|*.xlsx;*.xls"
            };
            if (dlg.ShowDialog() != true) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "导入并替换命令配置")) return;
            try
            {
                // 先读进新字典，两类都读取成功才换入；此前直接在正在使用的字典上加载（第一步即 Clear），读失败时命令已被清空
                var staged = await SecsConfigSafety.LoadFormulaStagedAsync(dlg.FileName);
                if (staged == null)
                {
                    MessageService.ShowMessage("读取 Excel 失败（需包含 IncentiveCommands 与 ResponseCommands 两个工作表），现有命令未做任何修改。详见日志。",
                        "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await SecsConfigSafety.ApplyFormulaAsync(_manager, staged.Value.Incentive, staged.Value.Response);
                await LoadCommandTreesAsync();
                _log.Append(null, $"命令导入完成: {dlg.FileName}", isSystem: true);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteExportCommandsAsync()
        {
            var dlg = new SaveFileDialog
            {
                Title    = "导出命令配置 (Excel)",
                Filter   = "Excel 文件 (*.xlsx)|*.xlsx",
                FileName = $"SecsGemCommands_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                await _manager.CommandManager.SaveIncentiveCommandsToExcelAsync(dlg.FileName);
                await _manager.CommandManager.SaveResponseCommandsToExcelAsync(dlg.FileName);
                _log.Append(null, $"命令导出完成: {dlg.FileName}", isSystem: true);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteReloadCommandsAsync()
        {
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "重新加载命令库")) return;
            try
            {
                var formula = _manager.CommandManager.FormulaConfiguration;
                await _manager.CommandManager.ReloadAllCommandsAsync(formula);
                await LoadCommandTreesAsync();
                _log.Append(null, "命令库已重新加载", isSystem: true);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"重新加载失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExecuteAddNewCommand()
        {
            var p = new DialogParameters();
            p.Add("DefaultStream",   (uint)1);
            p.Add("DefaultFunction", (uint)1);
            p.Add("LockSF",         false);

            DialogService.ShowDialog("CommandEditDialog", p, result =>
            {
                if (result.Result != ButtonResult.OK) return;
                var stream = result.Parameters.GetValue<uint>("Stream");
                var func   = result.Parameters.GetValue<uint>("Function");
                var name   = result.Parameters.GetValue<string>("CommandName");
                _ = RouteAndAddCommandAsync(stream, func, name);
            });
        }

        // ── 报文编辑器 ─────────────────────────────────────────────────────────

        private void ExecuteUpdateVariables()
        {
            if (_currentCommand?.Message == null) return;
            try
            {
                var msg = BuildSecsGemMessage();
                _manager.MessageUpdater.UpdateVariableNodesWithVIDValues(msg);
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    CurrentMessageNodes.Clear();
                    if (msg.RootNode != null)
                    {
                        var rootVm = SecsNodeViewModel.FromNodeMessage(msg.RootNode);
                        SubscribeVidEvents(rootVm);
                        CurrentMessageNodes.Add(rootVm);
                    }
                });
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"更新变量失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteSendAsync()
        {
            if (_currentCommand == null) return;
            try
            {
                var msg = BuildSecsGemMessage();
                if (msg.Function % 2 == 1 && WaitReply) msg.WBit = true;
                IsWBitWarningVisible = msg.Function % 2 == 1 && !WaitReply;

                _log.Append(msg, "→", isSystem: false);

                if (WaitReply && msg.WBit)
                {
                    string sysHex =SecsGemMessageTools.ByteArrayToHexStringWithSeparator(msg.SystemBytes.ToArray());
                    var  sent = await _manager.WaitSendMessageAsync(msg, sysHex);
                    if (!sent.Item1 ) _log.Append(null, "等待回复超时", isSystem: true);
                }
                else
                {
                    await _manager.SendMessageAsync(msg);
                }
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"发送失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExecuteSaveMessageAsync()
        {
            if (_currentCommand == null) return;
            if (!await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, $"保存命令报文 [{_currentCommand.Name}]")) return;
            try
            {
                var updatedMsg = BuildSecsGemMessage();
                updatedMsg.WBit = WaitReply;
                _currentCommand.Message = updatedMsg;

                bool isIncentive = _currentCommand.Function % 2 == 1;
                var commandStore = isIncentive
                    ? _manager.CommandManager.IncentiveCommands
                    : _manager.CommandManager.ResponseCommands;

                // 命令字典以名称为键。此前传 Key（SxFy），对库里加载的命令永远查不到、返回 false 被忽略——
                // 只是因为 _currentCommand 与字典里是同一个对象引用，原地改 Message 才碰巧生效
                if (!await commandStore.UpdateCommandInfo(_currentCommand.Name, _currentCommand.Name, _currentCommand))
                    _log.Append(null, $"⚠ 内存命令集中未找到命令 [{_currentCommand.Name}]，仅写入数据库", isSystem: true);

                using var scope = _db.BeginScope();
                if (isIncentive)
                {
                    var repo   = scope.GetRepository<IncentiveEntity>(SecsDbSet.IncentiveCommands);
                    var all    = (await repo.GetAllAsync()).ToList();
                    var entity = all.FirstOrDefault(e => e.ID == _currentCommand.ID);
                    if (entity != null) await repo.RemoveAsync(entity);
                    await repo.AddAsync(_currentCommand.GetIncentiveEntityFormSFCommand());
                }
                else
                {
                    var repo   = scope.GetRepository<ResponseEntity>(SecsDbSet.ResponseCommands);
                    var all    = (await repo.GetAllAsync()).ToList();
                    var entity = all.FirstOrDefault(e => e.ID == _currentCommand.ID);
                    if (entity != null) await repo.RemoveAsync(entity);
                    await repo.AddAsync(_currentCommand.GetResponseEntityFormSFCommand());
                }

                await scope.SaveChangesAsync();
                _log.Append(null, $"报文已保存: {_currentCommand.Key} {_currentCommand.Name}", isSystem: true);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"保存报文失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private SecsGemMessage BuildSecsGemMessage()
        {
            var msg = new SecsGemMessage
            {
                Stream      = _currentCommand?.Message?.Stream   ?? 1,
                Function    = _currentCommand?.Message?.Function ?? 1,
                WBit        = WaitReply,
                MessageId   = Guid.NewGuid().ToString(),
                SystemBytes = SecsGemMessageTools.GenerateSystemBytes(),
                IsIncoming  = false
            };
            if (CurrentMessageNodes.Count > 0)
                msg.RootNode = CurrentMessageNodes[0].ToNodeMessage();
            return msg;
        }

        // ── VID 事件 ───────────────────────────────────────────────────────────

        private void SubscribeVidEvents(SecsNodeViewModel vm)
        {
            if (vm == null) return;
            vm.VidSelectionRequested += OnVidSelectionRequested;
            vm.NodeAddRequested      += OnNodeAddRequested;
            foreach (var child in vm.Children)
                SubscribeVidEvents(child);
        }

        // 事件处理器可以直接写成 async void（EventHandler 签名不变），无需改事件定义；
        // 此前用 GetAwaiter().GetResult() 在 UI 线程上同步阻塞读库
        private async void OnNodeAddRequested(object sender, EventArgs e)
        {
            if (sender is not SecsNodeViewModel parentNode) return;
            List<VIDEntity> vids;
            try
            {
                using var scope = _db.BeginScope();
                vids = (await scope.GetRepository<VIDEntity>(SecsDbSet.VIDs).GetAllAsync()).ToList();
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"读取变量库失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var p = new DialogParameters();
            p.Add("Vids", (IEnumerable<VIDEntity>)vids);

            DialogService.ShowDialog("SecsNodeConfigDialog", p, result =>
            {
                if (result.Result != ButtonResult.OK) return;
                var dt    = result.Parameters.GetValue<DataType>("DataType");
                var isVar = result.Parameters.GetValue<bool>("IsVariableNode");
                var code  = result.Parameters.GetValue<uint>("VariableCode");
                var desc  = result.Parameters.GetValue<string>("VariableDescription");
                var val   = result.Parameters.GetValue<string>("Value");

                var newNode = new SecsNodeViewModel { DataType = dt, Value = val };
                if (isVar) newNode.SetVariableBinding(code, desc);

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    SubscribeVidEvents(newNode);
                    parentNode.Children.Add(newNode);
                });
            });
        }

        private async void OnVidSelectionRequested(object sender, EventArgs e)
        {
            if (sender is not SecsNodeViewModel nodeVm) return;
            try
            {
                List<VIDEntity> vids;
                using (var scope = _db.BeginScope())
                    vids = (await scope.GetRepository<VIDEntity>(SecsDbSet.VIDs).GetAllAsync()).ToList();

                if (!vids.Any())
                {
                    MessageService.ShowMessage("变量库 (VID) 为空，请先导入参数配置。",
                        "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    nodeVm.IsVariableNode = false;
                    return;
                }

                var p = new DialogParameters();
                p.Add("Vids", (IEnumerable<VIDEntity>)vids);

                DialogService.ShowDialog("VidSelectDialog", p, result =>
                {
                    if (result.Result != ButtonResult.OK)
                    {
                        nodeVm.IsVariableNode = false;
                        return;
                    }
                    var selectedVid = result.Parameters.GetValue<VIDEntity>("SelectedVid");
                    if (selectedVid != null)
                    {
                        nodeVm.VariableCode        = selectedVid.Code;
                        nodeVm.VariableDescription = $"{selectedVid.Code}";
                    }
                    else
                    {
                        nodeVm.IsVariableNode = false;
                    }
                });
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"VID 选择失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                nodeVm.IsVariableNode = false;
            }
        }

        // ── 数据库持久化辅助 ───────────────────────────────────────────────────

        private async Task PersistAddCommandToDbAsync(SFCommand cmd, bool isIncentive)
        {
            try
            {
                using var scope = _db.BeginScope();
                if (isIncentive)
                {
                    var repo = scope.GetRepository<IncentiveEntity>(SecsDbSet.IncentiveCommands);
                    await repo.AddAsync(cmd.GetIncentiveEntityFormSFCommand());
                }
                else
                {
                    var repo = scope.GetRepository<ResponseEntity>(SecsDbSet.ResponseCommands);
                    await repo.AddAsync(cmd.GetResponseEntityFormSFCommand());
                }
                await scope.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _log.Append(null, $"命令持久化失败: {ex.Message}", isSystem: true);
            }
        }

        private async Task PersistRemoveCommandFromDbAsync(string cmdId, bool isIncentive)
        {
            try
            {
                using var scope = _db.BeginScope();
                if (isIncentive)
                {
                    var repo   = scope.GetRepository<IncentiveEntity>(SecsDbSet.IncentiveCommands);
                    var entity = (await repo.FindAsync(e => e.ID == cmdId)).FirstOrDefault();
                    if (entity != null) { await repo.RemoveAsync(entity); await scope.SaveChangesAsync(); }
                }
                else
                {
                    var repo   = scope.GetRepository<ResponseEntity>(SecsDbSet.ResponseCommands);
                    var entity = (await repo.FindAsync(e => e.ID == cmdId)).FirstOrDefault();
                    if (entity != null) { await repo.RemoveAsync(entity); await scope.SaveChangesAsync(); }
                }
            }
            catch (Exception ex)
            {
                _log.Append(null, $"命令删除持久化失败: {ex.Message}", isSystem: true);
            }
        }
    }
}
