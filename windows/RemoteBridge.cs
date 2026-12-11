using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class BridgeLease
{
    public long expires { get; set; }
    public string[] watched { get; set; }
    public bool deferAnswers { get; set; }
}

internal sealed class BridgeRequest
{
    public string id { get; set; }
    public string chat { get; set; }
    public string kind { get; set; }
    public string question { get; set; }
    public string text { get; set; }
    public long expires { get; set; }
}

internal sealed class RemoteBridge
{
    private readonly string folder;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 4000000 };
    private readonly Dictionary<string, object> live = new Dictionary<string, object>();
    internal readonly HashSet<string> Watched = new HashSet<string>();
    internal bool Online { get; private set; }
    internal bool DeferAnswers { get; private set; }

    internal RemoteBridge(string settingsFolder)
    {
        folder = Path.Combine(settingsFolder, "bridge");
    }

    internal void Refresh()
    {
        Watched.Clear();
        Online = false;
        DeferAnswers = false;
        try
        {
            string path = Path.Combine(folder, "lease.json");
            if (!File.Exists(path)) return;
            BridgeLease lease = json.Deserialize<BridgeLease>(File.ReadAllText(path));
            if (lease == null || lease.expires <= UnixTime()) return;
            Online = true;
            DeferAnswers = lease.deferAnswers;
            foreach (string key in lease.watched ?? new string[0])
            {
                Guid id;
                if (Guid.TryParseExact(key, "D", out id))
                    Watched.Add(id.ToString("D"));
            }
        }
        catch (IOException) { }
        catch (ArgumentException) { }
        foreach (string id in live.Keys.Where(id => !Watched.Contains(id)).ToArray())
            live.Remove(id);
    }

    internal void Publish(IList<ConversationView> windows, ChatRow[] rows, DateTimeOffset? reset)
    {
        if (!Online)
        {
            live.Clear();
            return;
        }
        foreach (var view in windows.Where(item => item.Id != null && Watched.Contains(item.Id)))
        {
            string key = QuestionKey(view);
            string questionText = view.Question != null ? view.Question.Text : view.LatestAgentText;
            var messages = view.AgentMessages.Where(text => !String.IsNullOrWhiteSpace(text)).Reverse().Take(60).Reverse();
            live[view.Id] = new {
                observed = UnixTime(), busy = view.Busy,
                messages = messages.Select(text => new { id = QuestionPolicy.Key(text), text }).ToArray(),
                question = key == null ? null : new {
                    id = key, text = questionText ?? "Antigravity is waiting for input.",
                    recommendation = view.Question != null ? view.Question.OptionLabel :
                        view.RemoteRecommendation ? "Use the agent’s recommendation" : null
                }
            };
        }
        Write("snapshot.json", new {
            updated = UnixTime(), connected = windows.Count > 0, reset = reset.HasValue ? UnixTime(reset.Value) : 0L,
            chats = rows.Select(row => new { id = row.Id, title = row.Title, localWatch = row.Watched,
                autoAnswer = row.AutoAnswer, status = row.Status }).ToArray(),
            live
        });
    }

    internal void Process(IList<ConversationView> windows, bool paused)
    {
        if (!Online) return;
        string inbox = Path.Combine(folder, "inbox");
        if (!Directory.Exists(inbox)) return;
        foreach (var path in Directory.EnumerateFiles(inbox, "*.json").Take(32))
        {
            BridgeRequest request;
            try { request = json.Deserialize<BridgeRequest>(File.ReadAllText(path)); }
            catch (IOException) { continue; }
            catch (ArgumentException) { continue; }
            Guid id;
            if (request == null || !Guid.TryParseExact(request.id, "D", out id) ||
                Path.GetFileNameWithoutExtension(path) != id.ToString("D")) continue;
            var view = windows.FirstOrDefault(item => item.Id == request.chat);
            string error = paused ? "Desktop monitoring is paused." :
                !Watched.Contains(request.chat ?? "") ? "This conversation is not shared with Remote Control." :
                request.expires <= UnixTime() ? "The reply expired." : null;
            if (error == null && (view == null || view.Busy && !view.QuestionCard))
                continue;
            string claimed = Path.ChangeExtension(path, ".claimed");
            try { File.Move(path, claimed); }
            catch (IOException) { continue; }
            try
            {
                if (error == null)
                    error = Deliver(view, request);
                Write(Path.Combine("outbox", request.id + ".json"), new { ok = error == null, error });
            }
            catch (Exception)
            {
                Write(Path.Combine("outbox", request.id + ".json"),
                    new { ok = false, error = "Delivery could not be verified. Check the conversation before retrying." });
            }
            finally { File.Delete(claimed); }
        }
    }

    private static string QuestionKey(ConversationView view)
    {
        if (view.PermissionPrompt) return null;
        return view.Question == null ? view.RemoteQuestionKey : "question:" + view.Question.Key;
    }

    private static string Deliver(ConversationView initial, BridgeRequest request)
    {
        var view = ConversationView.Read(initial.Window);
        if (view == null || view.Id != request.chat || view.PermissionPrompt)
            return "Open the conversation and check for a desktop approval.";
        if (!String.IsNullOrEmpty(request.question) && request.question != QuestionKey(view))
            return "This question is no longer waiting for an answer.";
        if (request.kind == "recommend" && view.Question != null)
        {
            if (view.Question.Option == null) return "There is no selectable recommendation.";
            if (!view.Question.Selected && !DesktopAction.Select(view.Question.Option))
                return "The recommended option requires the desktop.";
            Thread.Sleep(250);
            var confirmed = ConversationView.Read(initial.Window);
            if (confirmed != null && confirmed.Id == request.chat && QuestionKey(confirmed) == request.question &&
                confirmed.Question != null && confirmed.Question.Selected && DesktopAction.Invoke(confirmed.Question.Submit))
                return null;
            return "The recommended option needs confirmation on the desktop.";
        }
        string message = request.kind == "recommend" && view.RemoteRecommendation ? QuestionPolicy.Reply :
            request.kind == "reply" ? request.text : null;
        if (String.IsNullOrWhiteSpace(message) || message.Length > 4000)
            return "Send a text reply of up to 4,000 characters.";
        if (view.QuestionCard)
        {
            if (view.Question == null || !DesktopAction.FillOther(view.Question.Other, message))
                return "This question’s text field could not be edited. Answer in Antigravity.";
            var confirmed = ConversationView.Read(initial.Window);
            if (confirmed != null && confirmed.Id == request.chat && QuestionKey(confirmed) == request.question &&
                confirmed.Question != null && DesktopAction.Invoke(confirmed.Question.Submit))
                return null;
            return "The answer is in the question card. Check it in Antigravity.";
        }
        if (view.Busy || view.ErrorKey != null || view.Draft != "" || !DesktopAction.EnterMessage(view, message))
            return "The conversation is busy, out of quota, or already has a draft.";
        Thread.Sleep(250);
        var fresh = ConversationView.Read(initial.Window);
        if (fresh == null || fresh.Id != request.chat || fresh.PermissionPrompt || fresh.Draft != message ||
            (!String.IsNullOrEmpty(request.question) && request.question != QuestionKey(fresh)))
            return "The draft could not be verified. Check Antigravity before retrying.";
        return DesktopAction.SubmitMessage(fresh) ? null : "The Send control is unavailable.";
    }

    private void Write(string name, object value)
    {
        string target = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        string temp = target + ".tmp";
        File.WriteAllText(temp, json.Serialize(value));
        if (File.Exists(target)) File.Replace(temp, target, null);
        else File.Move(temp, target);
    }

    private static long UnixTime()
    {
        return UnixTime(DateTimeOffset.UtcNow);
    }

    private static long UnixTime(DateTimeOffset value)
    {
        return (value.UtcTicks - new DateTime(1970, 1, 1).Ticks) / TimeSpan.TicksPerMillisecond;
    }
}
