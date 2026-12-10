using System.IO.Pipes;
using System.Text;
using Newtonsoft.Json;
using PF.Vision.VisionMaster.Protocol;

namespace PF.VisionMaster.Worker
{
    /// <summary>
    /// VisionMaster worker 入口。用法：<c>PF.VisionMaster.Worker.exe --pipe &lt;管道名&gt; --parent-pid &lt;主程序进程号&gt;</c>。
    /// <para>协议：命名管道，一行一条 UTF-8 JSON。主程序发 <see cref="WorkerRequest"/>，worker 回 Kind=Response 的
    /// <see cref="WorkerMessage"/>（同 Id）；SDK 回调（相机上下线、加密狗、服务状态、加载进度）随时以 Kind=Event 推送。</para>
    /// <para>管道名每次启动都不同，只服务一个连接：连接断开 = 主程序不要它了，释放方案后退出。
    /// 主程序崩溃时靠 parent-pid 监视兜底退出，不留孤儿进程占着方案句柄。</para>
    /// </summary>
    internal static class Program
    {
        internal static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            FloatFormatHandling = FloatFormatHandling.String,
            NullValueHandling = NullValueHandling.Include,
        };

        private static readonly object WriteGate = new object();
        private static StreamWriter? _writer;
        private static VisionMasterHost? _host;

        private static int Main(string[] args)
        {
            // Main 本身不碰任何 VisionMaster 类型：本机没装 VisionMaster 运行时（或版本 / 位数不符）时，
            // 加载 VM.Core 的失败发生在 RunCore 的 JIT 或执行里，这里能接住、写清楚原因，并用专门的退出码告诉主程序
            AppDomain.CurrentDomain.UnhandledException += (_, e) => WorkerLog.Error("未处理异常：" + e.ExceptionObject);
            try
            {
                return RunCore(args);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is TypeLoadException || ex is BadImageFormatException)
            {
                WorkerLog.Error("无法加载 VisionMaster SDK（VM.Core / VM.PlatformSDKCS / ImageSourceModuleCs），" +
                                "请确认本机已安装 VisionMaster 运行时（x64，版本与 worker 编译所用一致）：" + ex);
                return WorkerProtocol.ExitCodeSdkMissing;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int RunCore(string[] args)
        {
            string? pipeName = GetArg(args, "--pipe");
            if (string.IsNullOrEmpty(pipeName))
            {
                Console.Error.WriteLine("缺少 --pipe 参数");
                return 2;
            }

            WorkerLog.Cleanup();
            int.TryParse(GetArg(args, "--parent-pid"), out int parentPid);
            WorkerLog.Info($"启动：pipe={pipeName}，parentPid={parentPid}，worker {WorkerVersion}，SDK {VisionMasterHost.SdkVersion}");
            if (parentPid > 0) WatchParent(parentPid);

            try
            {
                using var server = new NamedPipeServerStream(pipeName!, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                server.WaitForConnection();
                WorkerLog.Info("主程序已连接");

                using var reader = new StreamReader(server, new UTF8Encoding(false));
                _writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };

                _host = new VisionMasterHost(PushEvent);
                bool shutdown = false;
                while (!shutdown && server.IsConnected)
                {
                    string? line = reader.ReadLine();
                    if (line == null) break;
                    if (line.Length == 0) continue;
                    var response = HandleLine(_host, line, ref shutdown);
                    Send(response);
                }
                WorkerLog.Info(shutdown ? "收到 Shutdown，退出" : "主程序已断开，释放方案后退出");
            }
            catch (Exception ex)
            {
                WorkerLog.Error("管道循环异常：" + ex);
            }
            finally
            {
                ReleaseHost();
            }
            return 0;
        }

        private static string WorkerVersion => typeof(Program).Assembly.GetName().Version?.ToString() ?? "";

        /// <summary>处理一条请求。所有异常都收敛成应答，单条请求不让 worker 挂掉。</summary>
        private static WorkerMessage HandleLine(VisionMasterHost host, string line, ref bool shutdown)
        {
            int id = 0;
            string? command = null;
            try
            {
                var request = JsonConvert.DeserializeObject<WorkerRequest>(line, Json)
                    ?? throw new InvalidRequestException("请求为空");
                id = request.Id;
                command = request.Command;
                if (request.ProtocolVersion != WorkerProtocol.Version)
                    throw new InvalidRequestException($"协议版本不一致：请求 {request.ProtocolVersion}，worker {WorkerProtocol.Version}");

                string? payload = null;
                switch (request.Command)
                {
                    case WorkerCommands.Ping:
                        payload = JsonConvert.SerializeObject(new PingResult
                        {
                            ProtocolVersion = WorkerProtocol.Version,
                            WorkerVersion = WorkerVersion,
                            SdkVersion = VisionMasterHost.SdkVersion,
                            ProcessId = System.Diagnostics.Process.GetCurrentProcess().Id,
                        }, Json);
                        break;

                    case WorkerCommands.LoadSolution:
                    {
                        var p = Payload<LoadSolutionPayload>(request.PayloadJson);
                        WorkerLog.Info("加载方案：" + p.Path);
                        var r = host.LoadSolution(p.Path, p.Password);
                        WorkerLog.Info($"方案已加载，耗时 {r.LoadMs:0}ms，模块告警 {r.ModuleLoadWarnings.Count} 条，相机 {string.Join(",", r.CameraSerials)}");
                        payload = JsonConvert.SerializeObject(r, Json);
                        break;
                    }

                    case WorkerCommands.CloseSolution:
                        host.CloseSolution();
                        break;

                    case WorkerCommands.DescribeSolution:
                        payload = JsonConvert.SerializeObject(host.DescribeSolution(), Json);
                        break;

                    case WorkerCommands.Run:
                    {
                        var swParse = System.Diagnostics.Stopwatch.StartNew();
                        var p = Payload<RunPayload>(request.PayloadJson);
                        swParse.Stop();
                        var r = host.Run(p);
                        r.Timings["ParseMs"] = (float)swParse.Elapsed.TotalMilliseconds;
                        payload = JsonConvert.SerializeObject(r, Json);
                        WorkerLog.Info($"Run {p.ProcedureName}：{r.FailureKind} " +
                                       string.Join(" ", r.Timings.Select(kv => $"{kv.Key}={kv.Value:0.#}")));
                        break;
                    }

                    case WorkerCommands.ListModules:
                    {
                        var p = Payload<ListModulesPayload>(request.PayloadJson);
                        payload = JsonConvert.SerializeObject(host.ListModules(p.ProcedureName), Json);
                        break;
                    }

                    case WorkerCommands.ListOutputs:
                    {
                        var p = Payload<ListOutputsPayload>(request.PayloadJson);
                        payload = JsonConvert.SerializeObject(host.ListOutputs(p.ProcedureName, p.ModuleName), Json);
                        break;
                    }

                    case WorkerCommands.Shutdown:
                        // 先释放 VmSolution 再回应——直接结束进程会弄坏 VisionMasterServer 的状态（0xE0000700，实测）
                        ReleaseHost();
                        shutdown = true;
                        break;

                    default:
                        throw new InvalidRequestException("未知命令：" + request.Command);
                }

                return new WorkerMessage { Kind = WorkerMessageKinds.Response, Id = id, Command = command, Ok = true, PayloadJson = payload };
            }
            catch (InvalidRequestException ex)
            {
                WorkerLog.Warn($"请求不合法（{command}）：{ex.Message}");
                return Fail(id, command, WorkerErrorCodes.InvalidRequest, ex.Message);
            }
            catch (NoSolutionException ex)
            {
                return Fail(id, command, WorkerErrorCodes.NoSolution, ex.Message);
            }
            catch (VM.PlatformSDKCS.VmException vex)
            {
                string msg = string.IsNullOrEmpty(vex.errorMessage) ? vex.Message : vex.errorMessage;
                WorkerLog.Error($"{command} VmException 0x{vex.errorCode:X8}：{msg}");
                return Fail(id, command, "0x" + vex.errorCode.ToString("X8"), msg);
            }
            catch (Exception ex)
            {
                WorkerLog.Error($"{command} 异常：{ex}");
                return Fail(id, command, ex.GetType().Name, ex.Message);
            }
        }

        private static WorkerMessage Fail(int id, string? command, string code, string message) => new WorkerMessage
        {
            Kind = WorkerMessageKinds.Response,
            Id = id,
            Command = command,
            Ok = false,
            ErrorCode = code,
            ErrorMessage = message,
        };

        private static T Payload<T>(string? json) where T : class
        {
            if (string.IsNullOrEmpty(json)) throw new InvalidRequestException("命令缺少参数");
            return JsonConvert.DeserializeObject<T>(json!, Json) ?? throw new InvalidRequestException("命令参数为空");
        }

        /// <summary>SDK 回调线程上推送事件（与应答共用一把写锁，一行一条不交错）。</summary>
        private static void PushEvent(string name, object payload)
        {
            Send(new WorkerMessage
            {
                Kind = WorkerMessageKinds.Event,
                Command = name,
                Ok = true,
                PayloadJson = JsonConvert.SerializeObject(payload, Json),
            });
        }

        private static void Send(WorkerMessage message)
        {
            string line = JsonConvert.SerializeObject(message, Json);
            lock (WriteGate)
            {
                try { _writer?.WriteLine(line); }
                catch (Exception ex) { WorkerLog.Warn($"写管道失败（{message.Command}）：{ex.Message}"); }
            }
        }

        private static readonly object HostGate = new object();

        private static void ReleaseHost()
        {
            lock (HostGate)
            {
                try { _host?.Dispose(); }
                catch (Exception ex) { WorkerLog.Warn("释放方案异常：" + ex.Message); }
                _host = null;
            }
        }

        /// <summary>监视主程序进程，主程序没了自己也退出（释放方案后）。</summary>
        private static void WatchParent(int parentPid)
        {
            var thread = new Thread(() =>
            {
                try { System.Diagnostics.Process.GetProcessById(parentPid).WaitForExit(); }
                catch { /* 已退出 */ }
                WorkerLog.Info("主程序已退出，worker 跟随退出");
                ReleaseHost();
                Environment.Exit(0);
            })
            { IsBackground = true, Name = "ParentWatcher" };
            thread.Start();
        }

        private static string? GetArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            return null;
        }
    }

    /// <summary>请求不合法（调用方的问题：流程 / 模块不存在、取图方式不符、图像数据不对）。</summary>
    internal sealed class InvalidRequestException : Exception
    {
        public InvalidRequestException(string message) : base(message) { }
    }

    /// <summary>尚未加载方案。</summary>
    internal sealed class NoSolutionException : Exception
    {
        public NoSolutionException() : base("尚未加载方案") { }
    }
}
