using System.Collections.Generic;
using System.Threading.Tasks;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>共用机构的只读关联反馈及配置导航；执行和停止沿用同一 IStationOperatorActions。</summary>
    public interface ISharedMechanismOperatorActions
    {
        Task<IReadOnlyList<SharedMechanismDisplay>> ReadSharedMechanismsAsync();
        void OpenSharedMechanismConfiguration(string mechanismId = null);
        void OpenSharedMechanismFeedback(string page, string name = null);
    }

    public sealed class SharedMechanismDisplay
    {
        public SharedMechanismDisplay(string id, string name, IReadOnlyList<SharedMechanismActionDisplay> actions,
            IReadOnlyList<SharedMechanismFeedbackDisplay> feedback)
        { Id = id; Name = name; Actions = actions; Feedback = feedback; }
        public string Id { get; }
        public string Name { get; }
        public IReadOnlyList<SharedMechanismActionDisplay> Actions { get; }
        public IReadOnlyList<SharedMechanismFeedbackDisplay> Feedback { get; }
    }

    public sealed class SharedMechanismActionDisplay
    {
        public SharedMechanismActionDisplay(string stationId, string actionId, string name, bool enabled)
        { StationId = stationId; ActionId = actionId; Name = name; Enabled = enabled; }
        public string StationId { get; }
        public string ActionId { get; }
        public string Name { get; }
        public bool Enabled { get; }
    }

    public sealed class SharedMechanismFeedbackDisplay
    {
        public SharedMechanismFeedbackDisplay(string name, string value, bool known, string page = null, string reference = null)
        { Name = name; Value = value; Known = known; Page = page; Reference = reference; }
        public string Name { get; }
        public string Value { get; }
        public bool Known { get; }
        public string Page { get; }
        public string Reference { get; }
    }
}
