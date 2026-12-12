using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ArchivumU.Models
{
    /// <summary>
    /// 串口对象帮助器模型 - 用于管理多个串口的交互
    /// </summary>
    public class SerialObjectHelperModel : IDisposable
    {
        /// <summary>
        /// 存储所有串口对象的字典，Key为串口名称
        /// </summary>
        private Dictionary<string, SerialPort> _serialPorts = new Dictionary<string, SerialPort>();

        /// <summary>
        /// 串口数据接收事件
        /// </summary>
        public event EventHandler<SerialDataReceivedEventArgs> DataReceived;

        /// <summary>
        /// 串口状态改变事件
        /// </summary>
        public event EventHandler<SerialStatusChangedEventArgs> StatusChanged;

        /// <summary>
        /// 获取所有已创建的串口名称
        /// </summary>
        public List<string> SerialPortNames => _serialPorts.Keys.ToList();

        /// <summary>
        /// 获取系统可用的串口列表
        /// </summary>
        /// <returns>可用串口名称数组</returns>
        public string[] GetAvailablePorts()
        {
            return SerialPort.GetPortNames();
        }

        public List<string> GetAllPortNames()
        {
            return SerialPort.GetPortNames().ToList();
        }

        public List<string> GetFreePortNames()
        {
            var allPorts = SerialPort.GetPortNames().ToList();
            var usedPorts = _serialPorts.Keys.ToList();
            return allPorts.Except(usedPorts).ToList();
        }

        /// <summary>
        /// 创建串口对象（不立即打开）
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <summary>
        /// 下位机固定使用 115200 8N1（见 firmware_keil/Serial/Serial.c 的 Uart1_Init）。
        /// ★ 原来这里写的是 9600：上位机按 9600 发，设备按 115200 收发，
        ///   双方收到的全是乱码，因此 AT+INFO 永远解析不出有效回包，
        ///   界面上就表现为「Err Not ArchivumU Device OR Port Used」/「添加设备失败」。
        ///   而这个错误与「串口被占用」的报错长得很像，很容易误判。
        /// </summary>
        public const int DefaultBaudRate = 115200;

        /// <param name="portName">串口名</param>
        /// <param name="baudRate">波特率</param>
        /// <param name="dataBits">数据位</param>
        /// <param name="parity">校验位</param>
        /// <param name="stopBits">停止位</param>
        /// <returns>是否创建成功</returns>
        public bool CreateSerialPort(string portName, int baudRate = DefaultBaudRate, int dataBits = 8,
                                     Parity parity = Parity.None, StopBits stopBits = StopBits.One)
        {
            try
            {
                if (_serialPorts.ContainsKey(portName))
                {
                    throw new InvalidOperationException($"串口 {portName} 已存在");
                }

                var serialPort = new SerialPort(portName, baudRate, parity, dataBits, stopBits);
                serialPort.DataReceived += SerialPort_DataReceived;
                serialPort.ErrorReceived += SerialPort_ErrorReceived;

                _serialPorts.Add(portName, serialPort);
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Created, null));
                return true;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 打开串口连接
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>是否连接成功</returns>
        public bool OpenPort(string portName)
        {
            try
            {
                if (!_serialPorts.TryGetValue(portName, out var serialPort))
                {
                    throw new InvalidOperationException($"串口 {portName} 不存在，请先创建");
                }

                if (serialPort.IsOpen)
                {
                    throw new InvalidOperationException($"串口 {portName} 已处于打开状态");
                }

                serialPort.Open();
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Opened, null));
                return true;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 关闭串口连接
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>是否断开成功</returns>
        public bool ClosePort(string portName)
        {
            try
            {
                if (!_serialPorts.TryGetValue(portName, out var serialPort))
                {
                    throw new InvalidOperationException($"串口 {portName} 不存在");
                }

                if (!serialPort.IsOpen)
                {
                    throw new InvalidOperationException($"串口 {portName} 已处于关闭状态");
                }

                serialPort.Close();
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Closed, null));
                return true;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 打开所有已创建的串口
        /// </summary>
        public void OpenAllPorts()
        {
            foreach (var portName in _serialPorts.Keys)
            {
                OpenPort(portName);
            }
        }

        /// <summary>
        /// 关闭所有已打开的串口
        /// </summary>
        public void CloseAllPorts()
        {
            foreach (var portName in _serialPorts.Keys)
            {
                ClosePort(portName);
            }
        }

        /// <summary>
        /// 删除串口对象
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>是否删除成功</returns>
        public bool RemoveSerialPort(string portName)
        {
            try
            {
                if (!_serialPorts.TryGetValue(portName, out var serialPort))
                {
                    throw new InvalidOperationException($"串口 {portName} 不存在");
                }

                // 如果串口处于打开状态，先关闭
                if (serialPort.IsOpen)
                {
                    serialPort.Close();
                }

                // 移除事件订阅
                serialPort.DataReceived -= SerialPort_DataReceived;
                serialPort.ErrorReceived -= SerialPort_ErrorReceived;

                // 释放资源
                serialPort.Dispose();
                _serialPorts.Remove(portName);

                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Removed, null));
                return true;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 发送数据（字节数组）
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <param name="data">要发送的字节数组</param>
        /// <returns>是否发送成功</returns>
        public bool SendData(string portName, byte[] data)
        {
            try
            {
                if (!_serialPorts.TryGetValue(portName, out var serialPort))
                {
                    throw new InvalidOperationException($"串口 {portName} 不存在");
                }

                if (!serialPort.IsOpen)
                {
                    throw new InvalidOperationException($"串口 {portName} 未打开");
                }

                serialPort.Write(data, 0, data.Length);
                return true;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 发送数据（字符串）
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <param name="data">要发送的字符串</param>
        /// <param name="encoding">编码方式</param>
        /// <returns>是否发送成功</returns>
        public bool SendData(string portName, string data, Encoding encoding = null)
        {
            try
            {
                if (encoding == null)
                {
                    encoding = Encoding.Default;
                }

                byte[] byteData = encoding.GetBytes(data);
                return SendData(portName, byteData);
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 发送数据（十六进制字符串）
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <param name="hexString">十六进制字符串（如 "A1 B2 C3"）</param>
        /// <returns>是否发送成功</returns>
        public bool SendHexData(string portName, string hexString)
        {
            try
            {
                // 移除所有空格和非十六进制字符
                string cleanedHex = new string(hexString.Where(c => !char.IsWhiteSpace(c)).ToArray());

                if (cleanedHex.Length % 2 != 0)
                {
                    throw new ArgumentException("十六进制字符串长度必须为偶数");
                }

                byte[] data = new byte[cleanedHex.Length / 2];
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = Convert.ToByte(cleanedHex.Substring(i * 2, 2), 16);
                }

                return SendData(portName, data);
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 读取指定长度的数据
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <param name="length">要读取的字节数</param>
        /// <returns>读取到的字节数组</returns>
        public byte[] ReadData(string portName, int length)
        {
            try
            {
                if (!_serialPorts.TryGetValue(portName, out var serialPort))
                {
                    throw new InvalidOperationException($"串口 {portName} 不存在");
                }

                if (!serialPort.IsOpen)
                {
                    throw new InvalidOperationException($"串口 {portName} 未打开");
                }

                byte[] data = new byte[length];
                int bytesRead = serialPort.Read(data, 0, length);

                if (bytesRead < length)
                {
                    Array.Resize(ref data, bytesRead);
                }

                return data;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return null;
            }
        }

        /// <summary>
        /// 读取所有可用数据
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>读取到的字节数组</returns>
        public byte[] ReadAllData(string portName)
        {
            try
            {
                if (!_serialPorts.TryGetValue(portName, out var serialPort))
                {
                    throw new InvalidOperationException($"串口 {portName} 不存在");
                }

                if (!serialPort.IsOpen)
                {
                    throw new InvalidOperationException($"串口 {portName} 未打开");
                }

                int bytesToRead = serialPort.BytesToRead;
                if (bytesToRead == 0)
                {
                    return new byte[0];
                }

                byte[] data = new byte[bytesToRead];
                serialPort.Read(data, 0, bytesToRead);
                return data;
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return null;
            }
        }

        /// <summary>
        /// 读取数据并转换为字符串
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <param name="encoding">编码方式</param>
        /// <returns>读取到的字符串</returns>
        public string ReadDataAsString(string portName, Encoding encoding = null)
        {
            try
            {
                byte[] data = ReadAllData(portName);
                if (data == null || data.Length == 0)
                {
                    return string.Empty;
                }

                if (encoding == null)
                {
                    encoding = Encoding.Default;
                }

                return encoding.GetString(data);
            }
            catch (Exception ex)
            {
                OnStatusChanged(new SerialStatusChangedEventArgs(portName, PortStatus.Error, ex.Message));
                return string.Empty;
            }
        }

        /// <summary>
        /// 检查串口是否存在
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>是否存在</returns>
        public bool PortExists(string portName)
        {
            return _serialPorts.ContainsKey(portName);
        }

        /// <summary>
        /// 检查串口是否打开
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>是否打开</returns>
        public bool IsPortOpen(string portName)
        {
            if (_serialPorts.TryGetValue(portName, out var serialPort))
            {
                return serialPort.IsOpen;
            }
            return false;
        }

        /// <summary>
        /// 获取串口状态
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>串口状态</returns>
        public PortStatus GetPortStatus(string portName)
        {
            if (!_serialPorts.TryGetValue(portName, out var serialPort))
            {
                return PortStatus.NotExists;
            }

            return serialPort.IsOpen ? PortStatus.Opened : PortStatus.Created;
        }

        /// <summary>
        /// 获取串口配置信息
        /// </summary>
        /// <param name="portName">串口名称</param>
        /// <returns>串口配置对象</returns>
        public SerialPortConfig GetPortConfig(string portName)
        {
            if (_serialPorts.TryGetValue(portName, out var serialPort))
            {
                return new SerialPortConfig
                {
                    PortName = serialPort.PortName,
                    BaudRate = serialPort.BaudRate,
                    DataBits = serialPort.DataBits,
                    Parity = serialPort.Parity,
                    StopBits = serialPort.StopBits,
                    IsOpen = serialPort.IsOpen
                };
            }
            return null;
        }

        /// <summary>
        /// 数据接收事件处理
        /// </summary>
        private void SerialPort_DataReceived(object sender, System.IO.Ports.SerialDataReceivedEventArgs e)
        {
            var serialPort = (SerialPort)sender;
            DataReceived?.Invoke(this, new SerialDataReceivedEventArgs(serialPort.PortName, e.EventType));
        }

        /// <summary>
        /// 错误接收事件处理
        /// </summary>
        private void SerialPort_ErrorReceived(object sender, SerialErrorReceivedEventArgs e)
        {
            var serialPort = (SerialPort)sender;
            OnStatusChanged(new SerialStatusChangedEventArgs(serialPort.PortName, PortStatus.Error,
                $"串口错误: {e.EventType}"));
        }

        /// <summary>
        /// 触发状态改变事件
        /// </summary>
        protected virtual void OnStatusChanged(SerialStatusChangedEventArgs e)
        {
            StatusChanged?.Invoke(this, e);
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            CloseAllPorts();

            foreach (var serialPort in _serialPorts.Values)
            {
                serialPort.DataReceived -= SerialPort_DataReceived;
                serialPort.ErrorReceived -= SerialPort_ErrorReceived;
                serialPort.Dispose();
            }

            _serialPorts.Clear();
        }

        public async Task<(bool Success, string Result)> QuickSendCommand(string portName, string command, int timeoutMs = 5000)
        {
            // 检查串口是否已被占用
            if (_serialPorts.ContainsKey(portName))
            {
                return (false, "串口已被占用");
            }

            SerialPort tempPort = null;
            string response = string.Empty;
            bool received = false;

            try
            {
                // 创建临时串口对象
                // ★ 这里原来是硬编码 9600，与固件的 115200 不匹配 ——
                //   这是「上位机读不到设备」的真正原因（串口助手用 115200 就正常）。
                tempPort = new SerialPort(portName, DefaultBaudRate, Parity.None, 8, StopBits.One);
                tempPort.ReadTimeout = timeoutMs;
                tempPort.WriteTimeout = timeoutMs;

                // 打开串口
                tempPort.Open();

                // 先清空发送前可能残留的旧数据，避免读到上一条命令的响应（如 ECHO）
                try
                {
                    tempPort.DiscardInBuffer();
                }
                catch { }

                // 发送指令
                tempPort.WriteLine(command);

                // 等待接收响应：持续累积直到出现明确的结束标记或短暂静默
                var startTime = DateTime.Now;
                int lastLength = 0;
                int idleCount = 0;
                while ((DateTime.Now - startTime).TotalMilliseconds < timeoutMs)
                {
                    string chunk = string.Empty;
                    try
                    {
                        chunk = tempPort.ReadExisting();
                    }
                    catch { }

                    if (!string.IsNullOrEmpty(chunk))
                    {
                        response += chunk;
                        idleCount = 0;
                    }
                    else if (response.Length > 0)
                    {
                        // 已收到内容后，若连续多次无新数据（约 250ms 静默）则视为接收完成
                        idleCount++;

                        // ★★★ 只有「已经拿到协议终止行」时才允许靠静默收工。
                        //   设备收到命令会先回一行回显/探针（如 RX7:AT+INFO），
                        //   正文要等它处理完才发：AT+INFO 约 200ms、AT+WRITE 可达 2.9s。
                        //   原来只要 response 非空、连续 5 轮（250ms）没新数据就 break，
                        //   于是经常只拿到探针行，解析必然失败 —— 界面就报
                        //   "Err Not ArchivumU Device OR Port Used"，和「串口被占用」的症状极像。
                        if (IsTerminal(response) && idleCount >= 5)
                        {
                            break;
                        }

                        // 兜底：迟迟等不到协议终止行时最多再等 3 秒（60 × 50ms），
                        // 避免把 5 秒超时全部耗光。
                        if (!IsTerminal(response) && idleCount >= 60)
                        {
                            break;
                        }
                    }

                    // 收到明确的结果标记后，再多等一小会儿把尾部数据收完
                    if (response.Length > 0 && IsTerminal(response))
                    {
                        // 继续循环，由上面的静默检测收尾
                        received = true;
                    }

                    lastLength = response.Length;
                    await Task.Delay(50);
                }

                // 返回前把噪声行清掉：设备可能先回一行回显探针 "RXn:<原文>"，
                // 或复位时打一行 "BOOT ..."，而所有 Parser 都假设 response 以
                // DATA+/INFO+/RESULT+ 开头 —— 多一行就整条解析失败。
                // 统一在收发层清洗，比逐个修改 Parser 可靠得多。
                return (received || response.Length > 0, ExtractProtocolLines(response));
            }
            catch (Exception ex)
            {
                return (false, $"错误: {ex.Message}");
            }
            finally
            {
                // 确保关闭并释放资源
                tempPort?.Close();
                tempPort?.Dispose();
            }
        }

        /// <summary>
        /// 只保留协议回包行，丢掉噪声行。
        ///
        /// 为什么需要：设备可能先回一行调试回显 `RXn:&lt;原文&gt;`（固件开了
        /// ARCHU_RX_ECHO_PROBE），复位时还会打一行 `BOOT 1.0.10 ...`。
        /// 而各 Parser（如 Parser_DATA.RX_DATA）都假设 response **以**
        /// `DATA+` / `INFO+` 这类前缀开头，多一行就整条解析失败，
        /// 表现为「创建块成功但列表空白」「块数 0」。
        /// 在收发层统一清洗，比逐个加强 Parser 可靠。
        /// 若一行协议行都没有，则原样返回（保留错误信息给上层提示）。
        /// </summary>
        private static string ExtractProtocolLines(string response)
        {
            if (string.IsNullOrEmpty(response))
                return response;

            var kept = new List<string>();
            foreach (var raw in response.Replace("\r", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("DATA+")     || line.StartsWith("ERR+")
                 || line.StartsWith("INFO+")     || line.StartsWith("RESULT+")
                 || line.StartsWith("AUTH+")     || line.StartsWith("USAGE+")
                 || line.StartsWith("VERSION+")  || line.StartsWith("ENCINFO+")
                 || line.StartsWith("INIT=0+"))
                {
                    kept.Add(line);
                }
            }

            return kept.Count > 0 ? string.Join("\r\n", kept) : response.Trim();
        }

        /// <summary>
        /// 判断已接收内容是否包含「结果性」结束标记，
        /// 用于判定一条命令的响应是否已经收完。
        /// </summary>
        private static bool IsTerminal(string response)
        {
            if (string.IsNullOrEmpty(response))
            {
                return false;
            }

            string s = response;
            return s.Contains("RESULT+")   // RESULT+0 / RESULT+1
                || s.Contains("DATA+")     // DATA+...
                || s.Contains("ERR+")      // ERR+<code>
                || s.Contains("AUTH+")     // AUTH+...
                || s.Contains("INFO+")     // INFO+...
                || s.Contains("STATUS+")   // STATUS+...
                || s.Contains("EOF");      // \EOF 结束标记
        }
    }

    /// <summary>
    /// 串口状态枚举
    /// </summary>
    public enum PortStatus
    {
        /// <summary>
        /// 不存在
        /// </summary>
        NotExists,
        /// <summary>
        /// 已创建
        /// </summary>
        Created,
        /// <summary>
        /// 已打开
        /// </summary>
        Opened,
        /// <summary>
        /// 已关闭
        /// </summary>
        Closed,
        /// <summary>
        /// 已移除
        /// </summary>
        Removed,
        /// <summary>
        /// 错误
        /// </summary>
        Error
    }

    /// <summary>
    /// 串口配置信息类
    /// </summary>
    public class SerialPortConfig
    {
        public string PortName { get; set; }
        public int BaudRate { get; set; }
        public int DataBits { get; set; }
        public Parity Parity { get; set; }
        public StopBits StopBits { get; set; }
        public bool IsOpen { get; set; }
    }

    /// <summary>
    /// 串口数据接收事件参数
    /// </summary>
    public class SerialDataReceivedEventArgs : EventArgs
    {
        public string PortName { get; }
        public SerialData DataEventType { get; }

        public SerialDataReceivedEventArgs(string portName, SerialData dataEventType)
        {
            PortName = portName;
            DataEventType = dataEventType;
        }
    }

    /// <summary>
    /// 串口状态改变事件参数
    /// </summary>
    public class SerialStatusChangedEventArgs : EventArgs
    {
        public string PortName { get; }
        public PortStatus Status { get; }
        public string Message { get; }

        public SerialStatusChangedEventArgs(string portName, PortStatus status, string message)
        {
            PortName = portName;
            Status = status;
            Message = message;
        }
    }
}