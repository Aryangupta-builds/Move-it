using System.Text;
using System.Text.Json;

namespace MoveIt;

// The "is the phone app open?" question, shared by the laptop's find page (PhoneFindUi.cs) and PhoneAppSource.
static class PhoneAppProtocol
{
    public const int Port = 50511;   // the phone app listens here while it is open
    public static readonly byte[] Query = Encoding.ASCII.GetBytes("MOVEIT-FIND?");

    public static bool TryReadReply(byte[] reply, out string name)
    {
        name = "";
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(reply));
            var root = doc.RootElement;
            if (!root.TryGetProperty("app", out var app) || app.GetString() != "moveit-phone") return false;
            name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (name.Length == 0) name = "Android phone";
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }   // not JSON, or not the expected shape
    }
}
