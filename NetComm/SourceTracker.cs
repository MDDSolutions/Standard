using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MDDNetComm
{
    public abstract class SourceTracker
    {
        public Guid ApplicationID { get; set; }
        public string MachineName { get; set; }
        public IPEndPoint IPEndPoint { get; set; }
        public long LastMessageID { get; set; }
        public TcpClient Client { get; set; }
        public AvgTimeSpan TimeOffset { get; set; } = new AvgTimeSpan();
        //public TimeSpan Latency { get; set; } = TimeSpan.Zero;
        public DateTime Clock
        {
            get
            {
                return ToRemoteTime(DateTime.Now).AddMilliseconds(7);// + Latency;
            }
        }
        /// <summary>
        /// Translates a timestamp created on the tracked remote machine into this machine's clock.
        /// </summary>
        public DateTime ToLocalTime(DateTime remoteTime)
        {
            return remoteTime + TimeOffset.Average;
        }
        /// <summary>
        /// Translates a timestamp created on this machine into the tracked remote machine's clock.
        /// </summary>
        public DateTime ToRemoteTime(DateTime localTime)
        {
            return localTime - TimeOffset.Average;
        }
        public void Process(CommMessage cm)
        {
            LastMessageID = cm.MessageID;
            TimeOffset.AddSample(cm.MessageReceiveTime - cm.MessageSentTime);

            //var local = Math.Abs(TimeOffset.Average.TotalMilliseconds);
            //var remote = Math.Abs(cm.Offset.TotalMilliseconds);

            //var diff = Math.Abs(local - remote) / 2.0;

            //Latency = TimeSpan.FromMilliseconds(diff);

            if (ApplicationID != cm.SourceApplicationID)
            {
                if (ApplicationID == Guid.Empty)
                    ApplicationID = cm.SourceApplicationID;
                else
                {
                    if (cm.SourceApplicationID == Guid.Empty)
                        throw new Exception("SourceTracker.Process: Sending process sent an empty Application ID - looks like it did not prepare the message");
                    else
                        throw new Exception("SourceTracker.Process: Wrong Application ID - this should never really happen");
                }

            }
            //TODO:  stats, lag time...
        }
        public override string ToString()
        {
            if (IPEndPoint.AddressFamily == AddressFamily.InterNetwork)
                return $"{MachineName}({IPEndPoint.Address}):{IPEndPoint.Port} - {ApplicationID}";
            else
                return $"{MachineName}:{IPEndPoint.Port} - {ApplicationID}";
        }
        public bool Connected { get; set; }
    }
    public class ClientTracker : SourceTracker
    {
        public ClientTracker(Guid applicationid, IPEndPoint ipendpoint, string machinename)
        {
            ApplicationID = applicationid;
            IPEndPoint = ipendpoint;
            MachineName = machinename;
        }
        public byte[] ReceivePacketBuffer { get; set; }
        public TcpServer Parent { get; set; }
        private async Task<CommMessage> ProcessMessage(CommMessage cm)
        {
            CommMessage resp = null;

            if (cm != null)
            {
                if (cm is ErrCommMessage)
                {
                    resp = cm;
                }
                else
                {
                    if (ApplicationID == Guid.Empty)
                    {
                        ApplicationID = cm.SourceApplicationID;
                        MachineName = cm.SourceMachine;
                        Parent.ClientTrackerGetOrAdd(ApplicationID, this);
                    }
                    Process(cm);
                    //TODO - maybe - if (cm is ShutdownCommMessage) ...

                    if (Parent.ProcessMessageMethod != null)
                    {
                        resp = await Parent.ProcessMessageMethod(this, cm).ConfigureAwait(false) ?? new AckCommMessage(cm);
                    }

                    if (resp == null) resp = new ErrCommMessage();
                }
            }
            if (resp != null) PrepareServerMessage(resp);
            return resp;
        }
        private long SentMessageID = 0;
        internal void PrepareServerMessage(CommMessage cm)
        {
            cm.MessageID = Interlocked.Increment(ref SentMessageID);
            cm.SourceApplicationID = Parent.ApplicationID;
            cm.SourceApplicationName = Parent.ApplicationName;
            cm.SourceMachine = Environment.MachineName;
            //cm.Offset = TimeOffset.Average;
        }
        // long: an int wrapped negative after ~2.1 billion spins, and "tinymessages < 10" then logged every one.
        private long tinymessages = 0;
        public async void ReadCallback(IAsyncResult ar)
        {
            var netstream = (NetworkStream)ar.AsyncState;
            CommMessage resp = null;
            bool sendresponse = true;
            try
            {
                var bytesreceived = netstream.EndRead(ar);
                if (bytesreceived == 0)
                {
                    // 2026-11-26: zero bytes is end-of-stream - the peer closed the connection. This used to be
                    // counted as a "tiny message" and followed by another BeginRead, which completes at once with
                    // zero bytes again: an endless loop on I/O threads. After a Modern Standby resume VideoPlayer
                    // spun here ~2 billion times, filled thousands of 25 MB NetComm logs, and starved its own
                    // SqlClient connections (pre-login handshake timeouts) until the process was killed.
                    sendresponse = false;
                    Disconnect();
                    return;
                }
                if (bytesreceived > 8)
                {
                    var msg = Util.ReadMessageBytesUntilMessageComplete(ReceivePacketBuffer, bytesreceived, netstream);

                    resp = await ProcessMessage(msg).ConfigureAwait(false);
                }
                else
                {
                    tinymessages++;
                    if (tinymessages < 10 || tinymessages % 25 == 0)
                        Util.Log($"WARNING (ClientTracker.ReadCallback): Tiny messages received: {tinymessages}");
                }
            }
            catch (IOException)
            {
                sendresponse = false;
                Disconnect();
            }
            catch (ObjectDisposedException)
            {
                sendresponse = false;
                Disconnect();
            }
            catch (Exception ex)
            {
                Parent.ClientTrackerError(this, ex);
                Util.Log(ex.ToString());
            }
            finally
            {
                if (sendresponse && Connected && !Parent.IsStopped)
                {
                    try
                    {
                        if (resp != null)
                        {
                            Util.SerializeAndSendMessageBytes(resp, netstream, Client.SendBufferSize);
                        }
                        if (Client.ReceiveBufferSize != ReceivePacketBuffer.Length)
                        {
                            Util.Log($"Client ReceiveBuffer resize - {ReceivePacketBuffer.Length} -> {Client.ReceiveBufferSize}");
                            ReceivePacketBuffer = new byte[Client.ReceiveBufferSize];
                        }
                        if (Connected && !Parent.IsStopped)
                            netstream.BeginRead(ReceivePacketBuffer, 0, ReceivePacketBuffer.Length, ReadCallback, netstream);
                    }
                    catch (ObjectDisposedException)
                    {
                        Disconnect();
                    }
                    catch (IOException)
                    {
                        Disconnect();
                    }
                    catch (SocketException)
                    {
                        Disconnect();
                    }
                }
            }
        }
        private int disconnected;
        /// <summary>
        /// Marks the tracker disconnected, closes its socket and notifies the server once. Reading stops
        /// because ReadCallback only re-arms while <see cref="SourceTracker.Connected"/> is true.
        /// </summary>
        private void Disconnect()
        {
            Connected = false;
            if (Interlocked.Exchange(ref disconnected, 1) != 0) return;
            try { Client?.Close(); } catch { }
            if (!Parent.IsStopped)
                Parent.ClientTrackerClientDisconnected(this);
        }
    }
    public class ServerTracker : SourceTracker
    {
        public ServerTracker(Guid applicationid, IPEndPoint ipendpoint, string machinename)
        {
            ApplicationID = applicationid;
            IPEndPoint = ipendpoint;
            MachineName = machinename;
        }
        public TcpClientComm Parent { get; set; }
        public async Task<CommMessage> SendMessage(CommMessage msg)
        {
            return await Parent.SendMessage(Client, msg, this).ConfigureAwait(false);
        }
    }
}
