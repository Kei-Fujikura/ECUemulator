// C# 7.3 / .NET Framework 4.8.1. Add references to System.Runtime.Serialization and System.Xml.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UartHost481
{
    public sealed class UartSilenceException : TimeoutException
    {
        public UartSilenceException() : base("ECU から UART 応答がありません。") { }
    }

    public sealed class SimulatorRequestException : Exception
    {
        public SimulatorRequestException(string message) : base(message) { }
    }

    public sealed class UartNotification
    {
        public string Channel { get; }
        public string Source { get; }
        public string CanId { get; }
        public long Sequence { get; }
        public byte[] Data { get; }

        internal UartNotification(string channel, string source, long sequence, byte[] data,string canId=null)
        {
            Channel = channel;
            Source = source;
            CanId = canId;
            Sequence = sequence;
            Data = data;
        }
    }

    /// <summary>One WebSocket per session. Use a new instance after loss of transport.</summary>
    public sealed class VirtualUartClient481 : IDisposable
    {
        [DataContract]
        private sealed class Command
        {
            [DataMember] public int version = 1;
            [DataMember] public string requestId = Guid.NewGuid().ToString("N");
            [DataMember] public string type;
            [DataMember] public string channel;
            [DataMember(EmitDefaultValue = false)] public string data;
        }

        [DataContract]
        private sealed class Frame
        {
            [DataMember] public string type { get; set; }
            [DataMember] public string data { get; set; }
        }

        [DataContract]
        private sealed class Message
        {
            [DataMember] public int version { get; set; }
            [DataMember] public string requestId { get; set; }
            [DataMember] public string type { get; set; }
            [DataMember] public string channel { get; set; }
            [DataMember] public string error { get; set; }
            [DataMember] public bool? subscribed { get; set; }
            [DataMember] public bool pending { get; set; }
            [DataMember] public Frame[] frames { get; set; }
            [DataMember] public string source { get; set; }
            [DataMember] public string id { get; set; }
            [DataMember] public long sequence { get; set; }
            [DataMember] public string data { get; set; }
        }

        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly SemaphoreSlim sendGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentQueue<UartNotification> notices = new ConcurrentQueue<UartNotification>();
        private readonly SemaphoreSlim available = new SemaphoreSlim(0);
        private readonly CancellationTokenSource closed = new CancellationTokenSource();
        private TaskCompletionSource<Message> pending;
        private Exception failure;
        private int disposed;
        private Task reader;
        private readonly Uri endpoint;

        public VirtualUartClient481(int port = 51000)
        {
            endpoint = new Uri("ws://127.0.0.1:" + port + "/ws/v1");
            socket.Options.Proxy = null;
        }

        public async Task ConnectAsync(CancellationToken token = default(CancellationToken))
        {
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            reader = ReceiveLoopAsync();
        }

        public static string Hex(byte[] data) => BitConverter.ToString(data).Replace("-", "");

        public static byte[] ParseHex(string hex)
        {
            if (hex == null) throw new ArgumentNullException(nameof(hex));
            hex = hex.Replace(" ", "");
            if ((hex.Length & 1) != 0) throw new FormatException("HEX は 1 バイト 2 桁です。");
            var result = new byte[hex.Length / 2];
            for (int i = 0; i < result.Length; i++)
                result[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return result;
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = new ArraySegment<byte>(new byte[4096]);
            var json = new DataContractJsonSerializer(typeof(Message));
            long last = 0;
            try
            {
                while (!closed.IsCancellationRequested)
                {
                    using (var stream = new MemoryStream())
                    {
                        WebSocketReceiveResult part;
                        do
                        {
                            part = await socket.ReceiveAsync(buffer, closed.Token).ConfigureAwait(false);
                            if (part.MessageType != WebSocketMessageType.Text)
                                throw new IOException("接続が閉じられたか、JSON テキスト以外を受信しました。");
                            if (stream.Length + part.Count > 1048576) throw new InvalidDataException("受信上限は 1 MiB です。");
                            stream.Write(buffer.Array, 0, part.Count);
                        } while (!part.EndOfMessage);
                        stream.Position = 0;
                        var message = (Message)json.ReadObject(stream);
                        if (message.type == "uart.notify" || message.type == "can.notify")
                        {
                            if (message.version != 1 || message.sequence != ++last || notices.Count >= 256)
                                throw new IOException("通知の連番不一致、または受信待ち行列の上限超過です。");
                            notices.Enqueue(new UartNotification(message.channel, message.source,
                                message.sequence, ParseHex(message.data),message.id));
                            available.Release();
                        }
                        else
                        {
                            var waiter = Volatile.Read(ref pending);
                            if (waiter == null || !waiter.TrySetResult(message))
                                throw new InvalidDataException("対応する要求がない応答です。");
                        }
                    }
                }
            }
            catch (Exception ex) { End(ex); }
        }

        private void End(Exception reason)
        {
            if (Interlocked.CompareExchange(ref failure, reason, null) != null) return;
            closed.Cancel();
            socket.Abort();
        }

        public async Task<UartNotification> ReadNotificationAsync(CancellationToken token)
        {
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(token, closed.Token))
            {
                try { await available.WaitAsync(wait.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                { throw new IOException("通知の受信が終了しました。", failure); }
                UartNotification item;
                if (!notices.TryDequeue(out item)) throw new InvalidDataException("通知キューの不整合");
                return item;
            }
        }

        private async Task<Message> CallAsync(Command command, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(command.channel)) throw new ArgumentException("channel");
            if (reader == null || closed.IsCancellationRequested)
                throw new IOException("接続がありません。", failure);
            var waiter = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[] json;
            using (var buffer = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(Command)).WriteObject(buffer, command);
                json = buffer.ToArray();
            }
            if (json.Length > 262144) throw new ArgumentException("送信 JSON がサーバー上限を超えています。");
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(token, closed.Token))
            {
                await sendGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    Volatile.Write(ref pending, waiter);
                    using (wait.Token.Register(() => waiter.TrySetCanceled()))
                    {
                        await socket.SendAsync(new ArraySegment<byte>(json), WebSocketMessageType.Text,
                            true, wait.Token).ConfigureAwait(false);
                        var result = await waiter.Task.ConfigureAwait(false);
                        if (result.error != null) throw new SimulatorRequestException(result.error);
                        if (result.version != 1 || result.requestId != command.requestId || result.channel != command.channel)
                            throw new InvalidDataException("応答の要求 ID またはチャンネルが一致しません。");
                        return result;
                    }
                }
                catch (SimulatorRequestException) { throw; }
                catch (Exception ex)
                {
                    // An interrupted in-flight write may have executed. Never replay automatically.
                    End(ex);
                    token.ThrowIfCancellationRequested();
                    throw new IOException("仮想 UART 通信が中断されました。", failure);
                }
                finally
                {
                    Volatile.Write(ref pending, null);
                    sendGate.Release();
                }
            }
        }

        public async Task SubscribeAsync(string channel, bool enabled, CancellationToken token)
        {
            await SubscribeCore("uart",channel,enabled,token).ConfigureAwait(false);
        }
        public Task SubscribeCanAsync(string channel,bool enabled,CancellationToken token)
        {
            return SubscribeCore("can",channel,enabled,token);
        }
        private async Task SubscribeCore(string protocol,string channel,bool enabled,CancellationToken token)
        {
            var command = new Command { channel = channel, type = protocol+(enabled ? ".subscribe" : ".unsubscribe") };
            var result = await CallAsync(command, token).ConfigureAwait(false);
            if (result.type != command.type || result.subscribed != enabled)
                throw new InvalidDataException("購読の変更に失敗しました。");
        }

        /// <summary>Send exactly one UART frame, including its header and terminator.</summary>
        public async Task<byte[]> RequestAsync(string channel, byte[] frame, TimeSpan timeout,
            CancellationToken token = default(CancellationToken))
        {
            if (frame == null || frame.Length == 0) throw new ArgumentException("frame");
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
            bool silent = false;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(timeout);
                try
                {
                    var command = new Command { channel = channel, type = "uart.tx", data = Hex(frame) };
                    var result = await CallAsync(command, deadline.Token).ConfigureAwait(false);
                    if (result.pending || result.frames == null || result.frames.Length > 1 ||
                        (result.frames.Length == 1 && result.frames[0].type != "uart.rx"))
                    {
                        var error = new InvalidDataException("ヘッダ・終端を含む完全な 1 フレームが必要です。");
                        End(error);
                        throw error;
                    }
                    if (result.frames.Length == 1 && result.frames[0].data != null)
                        return ParseHex(result.frames[0].data);
                    silent = true;
                    using (var wait = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, closed.Token))
                        await Task.Delay(Timeout.Infinite, wait.Token).ConfigureAwait(false);
                    throw new InvalidOperationException();
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    if (closed.IsCancellationRequested && !deadline.IsCancellationRequested)
                        throw new IOException("接続が終了しました。", failure);
                    if (silent) throw new UartSilenceException();
                    throw new TimeoutException("通信期限を超過しました。処理結果を確認してください。");
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            End(new ObjectDisposedException(nameof(VirtualUartClient481)));
            socket.Dispose();
        }
    }
}
