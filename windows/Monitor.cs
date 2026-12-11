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
                return (Preferences)Serializer.Deserialize(stream);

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

    internal MonitorEngine(string folder)
    {
        store = new PreferenceStore(folder);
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
        Connected = windows.Count > 0;
        foreach (ConversationView window in windows)
        {
            foreach (var link in window.Links.Values)
                known[link.Id] = link.Title;
            if (window.Id != null && !String.IsNullOrWhiteSpace(window.Title))
                known[window.Id] = window.Title;
        }
        if (Paused || preferences.Chats.Count == 0)
            return Rows();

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

        if (CanAct() && now - lastNavigation >= TimeSpan.FromSeconds(20))
            CheckAnotherChat(windows, now);
        return Rows();
    }

    private void CheckAnotherChat(IList<ConversationView> windows, DateTimeOffset now)
    {
        var candidates = preferences.Chats.Where(chat =>
            !windows.Any(view => view.Id == chat.Id) && windows.Any(view => view.Links.ContainsKey(chat.Id)))
            .OrderBy(chat => lastLook.ContainsKey(chat.Id) ? lastLook[chat.Id] : DateTimeOffset.MinValue);
        foreach (var chat in candidates)
        {
            if (lastLook.ContainsKey(chat.Id) && now - lastLook[chat.Id] < TimeSpan.FromSeconds(40))
                continue;
            var window = windows.First(view => view.Links.ContainsKey(chat.Id));
            if (window.Window == DesktopAction.GetForegroundWindow() && !DesktopAction.UserIsIdle())
            {
                status[chat.Id] = "در صف بررسی";
                continue;
            }
            if (window.Draft != null && window.Draft.Length > 0)
                continue;
            lastNavigation = now;
            lastLook[chat.Id] = now;
            if (CanAct() && DesktopAction.OpenConversation(window, chat.Id))
                status[chat.Id] = "در حال باز کردن چت";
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
                    Reset = chat != null && chat.Pending ? chat.Reset : null,
                    Status = chat == null ? "" : Paused ? "پایش متوقف است" :
                        (!Connected ? "منتظر Antigravity" : message ?? "در صف بررسی")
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
            return "Antigravity منتظر تأیید شماست";
        if (view.ErrorKey == null)
        {
            if (view.ComposerIdentified && chat.ErrorKey != null)
            {
                chat.ClearQuota();
                store.Save(preferences);
            }
            if (view.QuestionCard || view.TextQuestionKey != null)
                return chat.AutoAnswer ? AnswerQuestion(chat, view) : "منتظر پاسخ شما";
            return view.Busy ? "Antigravity در حال انجام کار است" : "در حال پایش";
        }
        if (chat.SubmittedKey == view.ErrorKey)
            return "درخواست ادامه ثبت شد";

        DateTimeOffset? baseline = QuotaParser.GetResetUtc(view.BaselineQuota, DateTimeOffset.Now);
        if (chat.ErrorKey != view.ErrorKey || baseline.HasValue && chat.Reset != baseline)
        {
            bool newError = chat.ErrorKey != view.ErrorKey;
            chat.Reset = baseline ?? QuotaParser.GetResetUtc(view.RelativeQuota, DateTimeOffset.Now);
            chat.ErrorKey = view.ErrorKey;
            if (newError)
            {
                chat.Model = view.Model;
                chat.PreparedKey = null;
            }
            store.Save(preferences);
        }
        if (!chat.Reset.HasValue)
            return "زمان ریست در پیام سهمیه پیدا نشد";
        if (now < chat.Reset.Value + ResetGrace)
            return "منتظر ریست سهمیه";
        if (view.Busy || !CanAct())
            return "در صف ادامه";
        if (String.IsNullOrEmpty(chat.Model) || view.Model != chat.Model)
            return "منتظر مدل " + chat.Model;
        if (view.Retry != null)
        {
            var fresh = ConversationView.Read(view.Window);
            if (!MatchesQuota(chat, fresh) || fresh.Retry == null || !CanAct())
                return "در حال بررسی چت";
            string prior = chat.SubmittedKey;
            chat.SubmittedKey = view.ErrorKey;
            store.Save(preferences);
            if (CanAct() && DesktopAction.Invoke(fresh.Retry))
                return "Retry درخواست شد";
            chat.SubmittedKey = prior;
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
            return "در صف پاسخ";
        if (view.Question != null)
        {
            string key = "question:" + view.Question.Key;
            if (chat.AnsweredKey == key)
                return "پاسخ خودکار ثبت شد";
            view = ConversationView.Read(view.Window);
            if (view == null || view.Id != chat.Id || view.Question == null || "question:" + view.Question.Key != key || !CanAct())
                return "در حال بررسی سؤال";
            if (!view.Question.Selected)
            {
                if (!DesktopAction.Select(view.Question.Option))
                    return "منتظر پاسخ شما";
                Thread.Sleep(250);
                view = ConversationView.Read(view.Window);
            }
            if (view == null || view.Id != chat.Id || view.Question == null || !view.Question.Selected ||
                "question:" + view.Question.Key != key || !CanAct())
                return "در حال بررسی گزینهٔ پیشنهادی";
            string prior = chat.AnsweredKey;
            chat.AnsweredKey = key;
            store.Save(preferences);
            if (CanAct() && DesktopAction.Invoke(view.Question.Submit))
                return "گزینهٔ پیشنهادی ارسال شد";
            chat.AnsweredKey = prior;
            store.Save(preferences);
            return "منتظر پاسخ شما";
        }
        if (view.TextQuestionKey == null)
            return "منتظر پاسخ شما";
        return Send(chat, view, "question:" + view.TextQuestionKey, QuestionPolicy.Reply, true);
    }

    private string Send(WatchedChat chat, ConversationView view, string key, string message, bool question)
    {
        if (question && chat.AnsweredKey == key)
            return "پاسخ خودکار ثبت شد";
        if (!CanAct())
            return "در صف ارسال";
        view = ConversationView.Read(view.Window);
        if (!Matches(chat, view, key, question))
            return "در حال بررسی چت";
        if (chat.PreparedKey != key)
        {
            if (view.Draft != String.Empty)
                return "منتظر خالی شدن کادر پیام";
            if (!CanAct() || !DesktopAction.EnterMessage(view, message))
                return "منتظر دسترسی به کادر پیام";
            chat.PreparedKey = key;
            store.Save(preferences);
            Thread.Sleep(300);
        }
        view = ConversationView.Read(view.Window);
        if (!Matches(chat, view, key, question) || view.Draft != message || !CanAct())
            return "در حال بررسی پیش‌نویس";
        string prior = question ? chat.AnsweredKey : chat.SubmittedKey;
        if (question) chat.AnsweredKey = key;
        else chat.SubmittedKey = key;
        store.Save(preferences);
        if (CanAct() && DesktopAction.SubmitMessage(view))
            return question ? "پاسخ برای ادامه ارسال شد" : "Continue ارسال شد";
        if (question) chat.AnsweredKey = prior;
        else chat.SubmittedKey = prior;
        store.Save(preferences);
        return "منتظر کنترل ارسال";
    }

    private bool Matches(WatchedChat chat, ConversationView view, string key, bool question)
    {
        return question ? view != null && view.Id == chat.Id && !view.Busy && !view.PermissionPrompt &&
            !view.QuestionCard && view.ErrorKey == null && "question:" + view.TextQuestionKey == key :
            MatchesQuota(chat, view);
    }
}
