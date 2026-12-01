using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskEngine.Configuration
{
    internal sealed partial class TaskNodeJsonConverter
    {
        private static void RequireCoordinatedPath(JObject data)
        {
            Require(data, "controllerId", JTokenType.String); Require(data, "firstAxis", JTokenType.String); Require(data, "secondAxis", JTokenType.String);
            RequireNumber(data, "startX"); RequireNumber(data, "startY"); RequireNumber(data, "startTolerance");
            Require(data, "profile", JTokenType.Object); Require(data, "segments", JTokenType.Array);
            foreach (var token in (JArray)data["segments"])
            {
                if (!(token is JObject segment)) throw new JsonSerializationException("路径段必须是对象：" + token.Path);
                Require(segment, "kind", JTokenType.String); Require(segment, "relative", JTokenType.Boolean);
                RequireNumber(segment, "x"); RequireNumber(segment, "y");
                if (string.Equals((string)segment["kind"], "Arc", System.StringComparison.OrdinalIgnoreCase))
                { RequireNumber(segment, "centerX"); RequireNumber(segment, "centerY"); Require(segment, "clockwise", JTokenType.Boolean); }
                foreach (string field in new[] { "startOutput", "endOutput" })
                {
                    if (segment[field] == null || segment[field].Type == JTokenType.Null) continue;
                    Require(segment, field, JTokenType.Object);
                    Require((JObject)segment[field], "name", JTokenType.String); Require((JObject)segment[field], "value", JTokenType.Boolean);
                }
            }
        }
    }
}
