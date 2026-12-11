using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Serialization;

public sealed class WatchedChat
{
    public string Id, Title, Model, ErrorKey, SubmittedKey, PreparedKey, AnsweredKey;
    public bool AutoAnswer;
    public long ResetTicks;
    public long SubmittedAtTicks;

    [XmlIgnore]
    internal DateTimeOffset? Reset
    {
        get { return ResetTicks > 0 ? new DateTimeOffset(ResetTicks, TimeSpan.Zero) : (DateTimeOffset?)null; }
        set { ResetTicks = value.HasValue ? value.Value.UtcTicks : 0; }
    }

    [XmlIgnore]
    internal bool Pending { get { return Reset.HasValue && ErrorKey != SubmittedKey; } }

    internal void ClearQuota()
    {
        Reset = null;
        ErrorKey = null;
        Model = null;
        if (PreparedKey != null && !PreparedKey.StartsWith("question:", StringComparison.Ordinal))
            PreparedKey = null;
    }
}

public sealed class Preferences
{
    public bool Paused;
    public List<WatchedChat> Chats = new List<WatchedChat>();
    public long QuotaResetTicks;
    public bool QuotaResetIsAbsolute;

    [XmlIgnore]
    internal DateTimeOffset? QuotaReset
    {
        get { return QuotaResetTicks > 0 ? new DateTimeOffset(QuotaResetTicks, TimeSpan.Zero) : (DateTimeOffset?)null; }
    }

    internal bool ObserveReset(DateTimeOffset? absolute, DateTimeOffset? relative, DateTimeOffset now, bool newCycle)
    {
        var existing = QuotaReset;
        if (absolute.HasValue)
        {
            if (!existing.HasValue || absolute.Value > now && (!QuotaResetIsAbsolute || absolute.Value > existing.Value))
            {
                QuotaResetTicks = absolute.Value.UtcTicks;
                QuotaResetIsAbsolute = true;
                return true;
            }
        }
        else if (relative.HasValue && (!existing.HasValue || newCycle && existing.Value <= now))
        {
            QuotaResetTicks = relative.Value.UtcTicks;
            QuotaResetIsAbsolute = false;
            return true;
        }
        return false;
    }
}

internal sealed class PreferenceStore
{
    private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Preferences));
    internal static readonly string DefaultFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AntigravityResume");
    private readonly string folder, file;

    internal PreferenceStore(string folder)
    {
        this.folder = folder;
        file = Path.Combine(folder, "chats.xml");
    }

    internal Preferences Load()
    {
        if (File.Exists(file))
            using (var stream = File.OpenRead(file))
            {
                var existing = (Preferences)Serializer.Deserialize(stream);
                if (existing.QuotaResetTicks == 0 && existing.Chats.Count > 0)
                    existing.QuotaResetTicks = existing.Chats.Max(chat => chat.ResetTicks);
                return existing;
            }

        var result = new Preferences();
        string previous = Path.Combine(DefaultFolder, "watch.dat");
        if (!File.Exists(previous))
            return result;
        var lines = File.ReadAllLines(previous);
        Guid id;
        DateTimeOffset reset;
        if (lines.Length != 10 || lines[0] != "AntigravityResume/1" ||
            !Guid.TryParseExact(lines[1], "D", out id))
            return result;
        result.Paused = lines[9] == "1";
        result.Chats.Add(new WatchedChat {
            Id = id.ToString("D"), Title = lines[2], Model = lines[3], ErrorKey = NonEmpty(lines[4]),
            SubmittedKey = NonEmpty(lines[6]), PreparedKey = NonEmpty(lines[7]),
            Reset = DateTimeOffset.TryParseExact(lines[8], "o", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out reset) ? reset : (DateTimeOffset?)null
        });
        result.QuotaResetTicks = result.Chats[0].ResetTicks;
        return result;
    }

    private static string NonEmpty(string value)
    {
        return String.IsNullOrEmpty(value) ? null : value;
    }

    internal void Save(Preferences value)
    {
        Directory.CreateDirectory(folder);
        string temporary = file + ".tmp";
        using (var stream = File.Create(temporary))
            Serializer.Serialize(stream, value);
        if (File.Exists(file))
            File.Replace(temporary, file, null);
        else
            File.Move(temporary, file);
    }
}

internal sealed class ChatRow
{
    internal string Id, Title, Status;
    internal bool Watched, AutoAnswer;
    internal DateTimeOffset? Reset;
}

internal sealed class MonitorEngine
{
    private static readonly TimeSpan ResetGrace = TimeSpan.FromSeconds(15);
    private readonly PreferenceStore store;
    private readonly RemoteBridge bridge;
    private readonly Preferences preferences;
    private readonly Dictionary<string, string> status = new Dictionary<string, string>();
    private readonly Dictionary<string, DateTimeOffset> lastLook = new Dictionary<string, DateTimeOffset>();
    private readonly Dictionary<string, string> known = new Dictionary<string, string>();
    private readonly object settings = new object();
    private readonly List<Action> changes = new List<Action>();
    private DateTimeOffset lastNavigation;
    private volatile bool pendingChanges;
    internal volatile bool Paused;
    internal volatile bool Exiting;
    internal bool Connected { get; private set; }
    internal DateTimeOffset? QuotaReset { get { return preferences.QuotaReset; } }

    internal MonitorEngine(string folder)
    {
        store = new PreferenceStore(folder);
        bridge = new RemoteBridge(folder);
        preferences = store.Load();
        Paused = preferences.Paused;
    }

    internal void Configure(string id, string title, bool? watched, bool? answer)
    {
        lock (settings)
        {
            pendingChanges = true;
            changes.Add(delegate
            {
                var existing = preferences.Chats.FirstOrDefault(item => item.Id == id);
                if (watched == false)
                {
                    if (existing != null)
                        preferences.Chats.Remove(existing);
                    return;
                }
                if (existing == null && watched == true)
                {
                    existing = new WatchedChat { Id = id, Title = title };
                    preferences.Chats.Add(existing);
                }
                if (existing != null && answer.HasValue)
                    existing.AutoAnswer = answer.Value;
            });
        }
    }

    internal ChatRow[] Check()
    {
        lock (settings)
        {
            if (changes.Count > 0 || preferences.Paused != Paused)
            {
                foreach (Action change in changes)
                    change();
                changes.Clear();
                preferences.Paused = Paused;
                store.Save(preferences);
                pendingChanges = false;
            }
        }
        if (Exiting)
            return Rows();

        var windows = ConversationView.ReadAll();
        bridge.Refresh();
        Connected = windows.Count > 0;
        foreach (ConversationView window in windows)
        {
            foreach (var link in window.Links.Values)
                known[link.Id] = link.Title;
            if (window.Id != null && !String.IsNullOrWhiteSpace(window.Title))
                known[window.Id] = window.Title;
        }
        DateTimeOffset wallTime = DateTimeOffset.Now;
        var observedBaseline = windows.Select(window => QuotaParser.GetResetUtc(window.BaselineQuota, wallTime))
            .Max();
        if (preferences.ObserveReset(observedBaseline, null, wallTime, false))
            store.Save(preferences);
        if (Paused)
        {
            var pausedRows = Rows();
            bridge.Process(windows, true);
            bridge.Publish(windows, pausedRows, QuotaReset);
            return pausedRows;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var chat in preferences.Chats)
        {
            var view = windows.FirstOrDefault(item => item.Id == chat.Id);
            if (view == null)
                continue;
            lastLook[chat.Id] = now;
            if (!String.IsNullOrWhiteSpace(view.Title) && view.Title != chat.Title)
            {
                chat.Title = view.Title;
                store.Save(preferences);
            }
            status[chat.Id] = Process(chat, view, now);
        }

        if (CanAct())
            bridge.Process(windows, false);
        if (CanAct() && now - lastNavigation >= TimeSpan.FromSeconds(12))
            CheckAnotherChat(windows, now);
        var rows = Rows();
        bridge.Publish(windows, rows, QuotaReset);
        return rows;
    }

    private void CheckAnotherChat(IList<ConversationView> windows, DateTimeOffset now)
    {
        foreach (var view in windows.Where(view => view.Id != null && bridge.Watched.Contains(view.Id)))
            lastLook[view.Id] = now;
        var candidates = preferences.Chats.Select(chat => chat.Id).Concat(bridge.Watched).Distinct().Where(id =>
            !windows.Any(view => view.Id == id) && windows.Any(view => view.Links.ContainsKey(id)))
            .OrderBy(id => lastLook.ContainsKey(id) ? lastLook[id] : DateTimeOffset.MinValue);
        foreach (var id in candidates)
        {
            if (lastLook.ContainsKey(id) && now - lastLook[id] < TimeSpan.FromSeconds(25))
                continue;
            var window = windows.First(view => view.Links.ContainsKey(id));
            if (window.Window == DesktopAction.GetForegroundWindow() && !DesktopAction.UserIsIdle())
            {
                status[id] = "Waiting to check";
                continue;
            }
            if (window.Draft != null && window.Draft.Length > 0)
                continue;
            lastNavigation = now;
            lastLook[id] = now;
            if (CanAct() && DesktopAction.OpenConversation(window, id))
                status[id] = "Opening conversation…";
            break;
        }
    }

    internal ChatRow[] Rows()
    {
        var current = preferences.Chats.ToDictionary(chat => chat.Id);
        return known.Concat(current.Where(pair => !known.ContainsKey(pair.Key))
            .Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value.Title)))
            .Select(pair =>
            {
                WatchedChat chat;
                string message;
                current.TryGetValue(pair.Key, out chat);
                status.TryGetValue(pair.Key, out message);
                return new ChatRow {
                    Id = pair.Key, Title = pair.Value, Watched = chat != null,
                    AutoAnswer = chat != null && chat.AutoAnswer,
                    Reset = chat != null && chat.ErrorKey != null && chat.ErrorKey != chat.SubmittedKey ?
                        preferences.QuotaReset : null,
                    Status = chat == null ? "" : Paused ? "Monitoring paused" :
                        (!Connected ? "Waiting for Antigravity" : message ?? "Waiting to check")
                };
            }).OrderByDescending(row => row.Watched).ThenBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private bool CanAct()
    {
        return !Paused && !Exiting && !pendingChanges;
    }

    private string Process(WatchedChat chat, ConversationView view, DateTimeOffset now)
    {
        if (view.PermissionPrompt)
            return "Antigravity is waiting for approval";
        if (view.ErrorKey == null)
        {
            if (view.ComposerIdentified && chat.ErrorKey != null)
            {
                chat.ClearQuota();
                store.Save(preferences);
            }
            if (view.QuestionCard || view.TextQuestionKey != null)
                return chat.AutoAnswer && !(bridge.DeferAnswers && bridge.Watched.Contains(chat.Id)) ?
                    AnswerQuestion(chat, view) : "Waiting for your answer";
            return view.Busy ? "Antigravity is working" : "Watching";
        }
        if (chat.SubmittedKey == view.ErrorKey)
            return "Resume requested";

        DateTimeOffset? baseline = QuotaParser.GetResetUtc(view.BaselineQuota, DateTimeOffset.Now);
        bool newError = chat.ErrorKey != view.ErrorKey;
        bool newCycle = newError && chat.SubmittedAtTicks > 0 &&
            preferences.QuotaReset.HasValue && chat.SubmittedAtTicks >= preferences.QuotaReset.Value.UtcTicks;
        var relative = newError ? QuotaParser.GetResetUtc(view.RelativeQuota, DateTimeOffset.Now) : null;
        bool resetChanged = preferences.ObserveReset(baseline, relative, now, newCycle);
        if (newError)
        {
            chat.ErrorKey = view.ErrorKey;
            chat.Model = view.Model;
            chat.PreparedKey = null;
        }
        if (newError || resetChanged)
            store.Save(preferences);
        if (!preferences.QuotaReset.HasValue)
            return "Waiting for the reset time";
        if (now < preferences.QuotaReset.Value + ResetGrace)
            return "Waiting for quota reset";
        if (view.Busy || !CanAct())
            return "Ready to resume";
        if (String.IsNullOrEmpty(chat.Model) || view.Model != chat.Model)
            return "Waiting for model " + chat.Model;
        if (view.Retry != null)
        {
            var fresh = ConversationView.Read(view.Window);
            if (!MatchesQuota(chat, fresh) || fresh.Retry == null || !CanAct())
                return "Checking conversation…";
            string prior = chat.SubmittedKey;
            long priorTime = chat.SubmittedAtTicks;
            chat.SubmittedKey = view.ErrorKey;
            chat.SubmittedAtTicks = DateTimeOffset.UtcNow.UtcTicks;
            store.Save(preferences);
            if (CanAct() && DesktopAction.Invoke(fresh.Retry))
                return "Retry requested";
            chat.SubmittedKey = prior;
            chat.SubmittedAtTicks = priorTime;
            store.Save(preferences);
        }
        return Send(chat, view, view.ErrorKey, DesktopAction.ContinueText, false);
    }

    private bool MatchesQuota(WatchedChat chat, ConversationView view)
    {
        if (view == null || view.Id != chat.Id || view.Busy || view.PermissionPrompt ||
            view.QuestionCard || view.ErrorKey != chat.ErrorKey || view.Model != chat.Model)
            return false;
        var baseline = QuotaParser.GetResetUtc(view.BaselineQuota, DateTimeOffset.Now);
        return !baseline.HasValue || DateTimeOffset.UtcNow >= baseline.Value + ResetGrace;
    }

    private string AnswerQuestion(WatchedChat chat, ConversationView view)
    {
        if (!CanAct())
            return "Answer queued";
        if (view.Question != null)
        {
            string key = "question:" + view.Question.Key;
            if (chat.AnsweredKey == key)
                return "Auto-answer sent";
            view = ConversationView.Read(view.Window);
            if (view == null || view.Id != chat.Id || view.Question == null || "question:" + view.Question.Key != key || !CanAct())
                return "Checking question…";
            if (!view.Question.Selected)
            {
                if (!DesktopAction.Select(view.Question.Option))
                    return "Waiting for your answer";
                Thread.Sleep(250);
                view = ConversationView.Read(view.Window);
            }
            if (view == null || view.Id != chat.Id || view.Question == null || !view.Question.Selected ||
                "question:" + view.Question.Key != key || !CanAct())
                return "Checking recommended option…";
            string prior = chat.AnsweredKey;
            chat.AnsweredKey = key;
            store.Save(preferences);
            if (CanAct() && DesktopAction.Invoke(view.Question.Submit))
                return "Recommended option submitted";
            chat.AnsweredKey = prior;
            store.Save(preferences);
            return "Waiting for your answer";
        }
        if (view.TextQuestionKey == null)
            return "Waiting for your answer";
        return Send(chat, view, "question:" + view.TextQuestionKey, QuestionPolicy.Reply, true);
    }

    private string Send(WatchedChat chat, ConversationView view, string key, string message, bool question)
    {
        if (question && chat.AnsweredKey == key)
            return "Auto-answer sent";
        if (!CanAct())
            return "Queued to send";
        view = ConversationView.Read(view.Window);
        if (!Matches(chat, view, key, question))
            return "Checking conversation…";
        if (chat.PreparedKey != key)
        {
            if (view.Draft != String.Empty)
                return "Waiting for an empty composer";
            if (!CanAct() || !DesktopAction.EnterMessage(view, message))
                return "Waiting for the composer";
            chat.PreparedKey = key;
            store.Save(preferences);
            Thread.Sleep(300);
        }
        view = ConversationView.Read(view.Window);
        if (!Matches(chat, view, key, question) || view.Draft != message || !CanAct())
            return "Checking draft…";
        string prior = question ? chat.AnsweredKey : chat.SubmittedKey;
        long priorTime = chat.SubmittedAtTicks;
        if (question) chat.AnsweredKey = key;
        else
        {
            chat.SubmittedKey = key;
            chat.SubmittedAtTicks = DateTimeOffset.UtcNow.UtcTicks;
        }
        store.Save(preferences);
        if (CanAct() && DesktopAction.SubmitMessage(view))
            return question ? "Answer sent" : "Continue sent";
        if (question) chat.AnsweredKey = prior;
        else
        {
            chat.SubmittedKey = prior;
            chat.SubmittedAtTicks = priorTime;
        }
        store.Save(preferences);
        return "Waiting for Send";
    }

    private bool Matches(WatchedChat chat, ConversationView view, string key, bool question)
    {
        return question ? view != null && view.Id == chat.Id && !view.Busy && !view.PermissionPrompt &&
            !view.QuestionCard && view.ErrorKey == null && "question:" + view.TextQuestionKey == key :
            MatchesQuota(chat, view);
    }
}
