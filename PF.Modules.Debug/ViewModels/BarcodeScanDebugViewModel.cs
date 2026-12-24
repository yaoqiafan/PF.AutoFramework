using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Device.Hardware.BarcodeScan;
using PF.Infrastructure.Hardware;
using PF.UI.Infrastructure.PrismBase;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>扫码枪调试 ViewModel</summary>
    public class BarcodeScanDebugViewModel : RegionViewModelBase
    {
        private IBarcodeScan _scanner;
        private BaseDevice _baseDevice;
        private readonly DispatcherTimer _pollingTimer;
        private CancellationTokenSource _cts;

        /// <summary>初始化扫码枪调试 ViewModel</summary>
        public BarcodeScanDebugViewModel()
        {
            InitializeCommands();

            _pollingTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _pollingTimer.Tick += OnPollingTimerTick;
        }

        #region 【Prism 导航生命周期】

        /// <summary>导航进入时加载扫码枪设备数据</summary>
        public override void OnNavigatedTo(NavigationContext navigationContext)
        {
            base.OnNavigatedTo(navigationContext);

            if (navigationContext.Parameters.ContainsKey("Device"))
            {
                _scanner = navigationContext.Parameters.GetValue<IBarcodeScan>("Device");
                _baseDevice = _scanner as BaseDevice;

                if (_baseDevice != null)
                {
                    DeviceName = _baseDevice.DeviceName;
                    DeviceDescription = $"设备类别: {_baseDevice.Category} | 模拟状态: {(_baseDevice.IsSimulated ? "是" : "否")}";
                }

                if (_scanner != null)
                {
                    // 刷新接口特有的网络属性
                    RaisePropertyChanged(nameof(IpAddress));
                    RaisePropertyChanged(nameof(TriggerPort));
                    RaisePropertyChanged(nameof(UserPort));
                    RaisePropertyChanged(nameof(TimeOutMs));

                    _pollingTimer.Start();
                }
            }
        }

        /// <summary>导航离开时停止轮询</summary>
        public override void OnNavigatedFrom(NavigationContext navigationContext)
        {
            base.OnNavigatedFrom(navigationContext);
            _pollingTimer.Stop();
            _cts?.Cancel();
        }

        #endregion

        #region 【设备信息与状态属性】

        private string _deviceName = "未选中扫码枪";
        /// <summary>获取或设置设备名称</summary>
        public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }

        private string _deviceDescription = "等待设备接入...";
        /// <summary>获取或设置设备描述</summary>
        public string DeviceDescription { get => _deviceDescription; set => SetProperty(ref _deviceDescription, value); }

        private bool _isConnected;
        /// <summary>获取或设置是否已连接</summary>
        public bool IsConnected { get => _isConnected; set => SetProperty(ref _isConnected, value); }

        private bool _hasAlarm;
        /// <summary>获取或设置是否报警</summary>
        public bool HasAlarm { get => _hasAlarm; set => SetProperty(ref _hasAlarm, value); }

        private bool _isConnecting;
        /// <summary>获取或设置是否正在连接（连接含重试可能持续数秒，期间禁用连接按钮防重复点击）</summary>
        public bool IsConnecting { get => _isConnecting; set => SetProperty(ref _isConnecting, value); }

        // --- IBarcodeScan 接口专有属性 ---
        /// <summary>获取 IP 地址</summary>
        public string IpAddress => _scanner?.IPAdress ?? "0.0.0.0";
        /// <summary>获取触发端口</summary>
        public int TriggerPort => _scanner?.TiggerPort ?? 0;
        /// <summary>获取用户端口</summary>
        public int UserPort => _scanner?.UserPort ?? 0;
        /// <summary>获取超时时间(ms)</summary>
        public int TimeOutMs => _scanner?.TimeOutMs ?? 0;

        private bool _isScanning;
        /// <summary>获取或设置是否正在扫码</summary>
        public bool IsScanning { get => _isScanning; set => SetProperty(ref _isScanning, value); }

        private string _lastBarcode = "等待扫码...";
        /// <summary>获取或设置最后一次扫码结果</summary>
        public string LastBarcode { get => _lastBarcode; set => SetProperty(ref _lastBarcode, value); }

        private string _userInfoInput = "1"; // 默认参数集测试值
        /// <summary>获取或设置用户参数输入</summary>
        public string UserInfoInput { get => _userInfoInput; set => SetProperty(ref _userInfoInput, value); }

        /// <summary>获取扫码历史记录列表</summary>
        public ObservableCollection<ScanRecord> ScanHistory { get; } = new ObservableCollection<ScanRecord>();

        private BitmapSource _scanImage;
        /// <summary>获取或设置最近一次触发采集到的图像（不支持图像采集/取图失败时为 null）</summary>
        public BitmapSource ScanImage { get => _scanImage; set => SetProperty(ref _scanImage, value); }

        #endregion

        #region 【控制命令定义】

        /// <summary>连接命令</summary>
        public DelegateCommand ConnectCommand { get; private set; }
        /// <summary>断开连接命令</summary>
        public DelegateCommand DisconnectCommand { get; private set; }
        /// <summary>复位命令</summary>
        public DelegateCommand ResetCommand { get; private set; }

        /// <summary>触发扫码命令</summary>
        public DelegateCommand TriggerScanCommand { get; private set; }
        /// <summary>切换用户参数命令</summary>
        public DelegateCommand ChangeUserParamCommand { get; private set; }
        /// <summary>清除历史命令</summary>
        public DelegateCommand ClearHistoryCommand { get; private set; }
        /// <summary>模拟硬件报警命令</summary>
        public DelegateCommand SimulateAlarmCommand { get; private set; }

        private void InitializeCommands()
        {
            ConnectCommand = new DelegateCommand(async () =>
            {
                if (_baseDevice == null) return;
                IsConnecting = true;
                try
                {
                    await _baseDevice.ConnectAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    UpdateScanResult($"连接异常: {ex.Message}");
                }
                finally
                {
                    IsConnecting = false;
                    IsConnected = _baseDevice.IsConnected;
                }
            }, () => !IsConnecting).ObservesProperty(() => IsConnecting);
            DisconnectCommand = new DelegateCommand(async () => { if (_baseDevice != null) await _baseDevice.DisconnectAsync(); });
            ResetCommand = new DelegateCommand(async () => { if (_baseDevice != null) await _baseDevice.ResetAsync(CancellationToken.None); });

            TriggerScanCommand = new DelegateCommand(async () =>
            {
                if (_scanner == null) return;
                RefreshCancellationToken();
                IsScanning = true;
                try
                {
                    // 调用接口定义的 Tigger 方法
                    var result = await _scanner.Tigger(_cts.Token);
                    UpdateScanResult(result.IsSuccess ? result.CodesText : result.ErrorMessage);

                    if (result.IsSuccess)
                    {
                        await _scanner.FetchLatestImageAsync(_cts.Token);
                        ScanImage = BuildBitmapSource(_scanner.LastImageData, _scanner.LastImageWidth, _scanner.LastImageHeight, _scanner.LastImagePixelFormat);
                    }
                }
                catch (TaskCanceledException) { }
                catch (Exception ex)
                {
                    UpdateScanResult($"扫码异常: {ex.Message}");
                }
                finally
                {
                    IsScanning = false;
                }
            });

            ChangeUserParamCommand = new DelegateCommand(async () =>
            {
                if (_scanner == null || string.IsNullOrWhiteSpace(UserInfoInput)) return;
                RefreshCancellationToken();
                try
                {
                    bool success = await _scanner.ChangeUserParam(UserInfoInput, _cts.Token);
                    UpdateScanResult($"切换参数集 [ {UserInfoInput} ] : {(success ? "成功" : "失败")}");
                }
                catch (Exception ex)
                {
                    UpdateScanResult($"切换参数异常: {ex.Message}");
                }
            });

            ClearHistoryCommand = new DelegateCommand(() => ScanHistory.Clear());
            SimulateAlarmCommand = new DelegateCommand(() =>
            {
                _baseDevice?.SimulateAlarm(AlarmCodes.Hardware.BarcodeReaderError, "调试页面手动模拟扫码枪报警");
            });
        }

        private void RefreshCancellationToken()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
        }

        #endregion

        #region 【数据处理与定时轮询】

        private void OnPollingTimerTick(object sender, EventArgs e)
        {
            if (_baseDevice == null) return;
            IsConnected = _baseDevice.IsConnected;
            HasAlarm = _baseDevice.HasAlarm;
        }

        private void UpdateScanResult(string result)
        {
            if (string.IsNullOrWhiteSpace(result)) return;

            LastBarcode = result;
            ScanHistory.Insert(0, new ScanRecord
            {
                Time = DateTime.Now.ToString("HH:mm:ss.fff"),
                Barcode = result
            });

            if (ScanHistory.Count > 100)
            {
                ScanHistory.RemoveAt(ScanHistory.Count - 1);
            }
        }

        /// <summary>
        /// 将 <see cref="IBarcodeScan"/> 接口暴露的原始图像数据转换为可供 WPF 显示的 <see cref="BitmapSource"/>。
        /// 无数据或像素格式不支持时返回 null（界面按需显示"暂无图像"占位）。
        /// </summary>
        private static BitmapSource BuildBitmapSource(byte[] data, int width, int height, BarcodeImagePixelFormat pixelFormat)
        {
            try
            {
                if (data == null || data.Length == 0 || width <= 0 || height <= 0)
                    return null;

                switch (pixelFormat)
                {
                    case BarcodeImagePixelFormat.Mono8:
                        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, data, width);
                        bitmap.Freeze();
                        return bitmap;

                    case BarcodeImagePixelFormat.Jpeg:
                        using (var ms = new MemoryStream(data))
                        {
                            var image = new BitmapImage();
                            image.BeginInit();
                            image.CacheOption = BitmapCacheOption.OnLoad;
                            image.StreamSource = ms;
                            image.EndInit();
                            image.Freeze();
                            return image;
                        }

                    default:
                        return null;
                }
            }
            catch
            {
                return null;
            }
        }

        #endregion
    }

    /// <summary>扫码记录</summary>
    public class ScanRecord
    {
        /// <summary>扫码时间</summary>
        public string Time { get; set; }
        /// <summary>条码内容</summary>
        public string Barcode { get; set; }
    }
}