using log4net;
using PF.Core.Constants;
using PF.Core.Interfaces.Logging;
using PF.Infrastructure.Logging;
using PF.Modules.Logging.ViewModels;
using PF.Modules.Logging.Views;
using PF.UI.Infrastructure.Navigation;
using PF.UI.Infrastructure.Operation;
using System.Reflection;

namespace PF.Modules.Logging
{
    /// <summary>
    /// 日志模块 - Prism模块实现
    /// </summary>
    public class LoggingModule : IModule
    {
        private readonly IRegionManager _regionManager;
        private readonly CategoryLogger _uiLogger;

        /// <summary>初始化日志模块</summary>
        public LoggingModule(IRegionManager regionManager, ILogService logService)
        {
            _regionManager = regionManager ?? throw new ArgumentNullException(nameof(regionManager));
            _uiLogger = CategoryLoggerFactory.System(logService ?? throw new ArgumentNullException(nameof(logService)));
        }

        /// <summary>模块初始化时注册视图和菜单</summary>
        public void OnInitialized(IContainerProvider containerProvider)
        {
            try
            {
                // 注册视图到区域
                _regionManager.RegisterViewWithRegion(NavigationConstants.Regions.LoggingListRegion, NavigationConstants.Views.LoggingListView);

                // 记录模块初始化日志
                _uiLogger.Info("日志模块初始化完成");
            }
            catch (Exception ex)
            {
                // 使用备用方式记录错误
                LogFallbackError("日志模块初始化失败", ex);
            }

            // 解析导航服务并扫描当前程序集自动注册菜单
            var navMenuService = containerProvider.Resolve<INavigationMenuService>();
            navMenuService.RegisterAssembly(Assembly.GetExecutingAssembly());

            OperationLogKeyRegistry.RegisterAssembly(Assembly.GetExecutingAssembly());
        }

        /// <summary>注册日志模块的视图</summary>
        public void RegisterTypes(IContainerRegistry containerRegistry)
        {
            try
            {
                containerRegistry.RegisterForNavigation<LogListView, LogListViewModel>(NavigationConstants.Views.LoggingListView);

                containerRegistry.RegisterForNavigation<LogManagementView, LogManagementViewModel>(NavigationConstants.Views.LogManagementView);
            }
            catch (Exception ex)
            {
                // 注册失败时的备用日志
                LogFallbackError("日志模块类型注册失败", ex);
                throw;
            }
        }

        #region 辅助方法
        private void LogFallbackError(string message, Exception ex)
        {
            // 当日志服务不可用时的备用日志记录
            try
            {
                // 1. 尝试使用log4net直接记录
                var logger = LogManager.GetLogger(typeof(LoggingModule));
                logger.Error($"{message}: {ex.Message}", ex);

                // 2. 输出到调试窗口
                System.Diagnostics.Debug.WriteLine($"[LOG_FALLBACK] {message}: {ex.Message}");
            }
            catch
            {
                // 所有备用方案都失败时，静默处理
            }
        }
        #endregion
    }
}