namespace MotionControl.Communications
{
    public enum CommunicationState { Disconnected, Connecting, Listening, Connected, Faulted }

    /// <summary>当前会话的只读观察值，接收内容来自真实传输层。</summary>
    public sealed class CommunicationStatus
    {
        public string ConnectionId { get; }
        public CommunicationState State { get; }
        public string Detail { get; }
        public string LastSent { get; }
        public string LastReceived { get; }
        /// <summary>最近一次完成解析和会话核对的读取报文，区别于后台新到达但尚未读取的报文。</summary>
        public string LastReadReceived { get; }
        public int PendingFrames { get; }
        internal CommunicationStatus(string connectionId, CommunicationState state, string detail, string lastSent, string lastReceived,
            int pendingFrames = 0, string lastReadReceived = null)
        { ConnectionId = connectionId; State = state; Detail = detail; LastSent = lastSent; LastReceived = lastReceived;
            PendingFrames = pendingFrames; LastReadReceived = lastReadReceived; }
    }
}
