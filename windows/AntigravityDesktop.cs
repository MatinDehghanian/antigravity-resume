using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

internal sealed class ConversationLink
{
    internal string Id, Title;
    internal AutomationElement Element;
}

internal sealed class NativeQuestion
{
    internal string Key, Text, OptionLabel;
    internal AutomationElement Option, Submit, Other;
    internal bool Selected;
}

internal sealed class ConversationView
{
    private static readonly Regex ConversationRoute = new Regex(
        @"^https?://(?:127\.0\.0\.1|localhost)(?::\d+)?/c/(?<id>[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})(?:[/?#]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QuotaError = new Regex(
        @"(?:individual quota reached|model quota|baseline quota|quota (?:has been )?(?:reached|exceeded|limit|exhausted)|resource exhausted|usage limit|rate limit)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ErrorIdentifier = new Regex(
        @"^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}(?:-\d+)?$", RegexOptions.IgnoreCase);

    internal readonly IntPtr Window;
    internal string Id, Title, Model, ErrorKey, RelativeQuota, BaselineQuota;
    internal string Draft;
    internal string TextQuestionKey;
    internal string LatestAgentText, RemoteQuestionKey;
    internal readonly List<string> AgentMessages = new List<string>();
    internal bool RemoteRecommendation;
    internal bool Busy, ComposerIdentified, QuestionCard, PermissionPrompt;
    internal AutomationElement Retry, Composer, Send;
    internal NativeQuestion Question;
    internal readonly Dictionary<string, ConversationLink> Links = new Dictionary<string, ConversationLink>();

    private ConversationView(IntPtr window)
    {
        Window = window;
    }

    internal static IList<ConversationView> ReadAll()
    {
        var result = new List<ConversationView>();
        foreach (Process process in Process.GetProcessesByName("Antigravity"))
        {
            using (process)
            {
                try
                {
                    if (process.MainWindowHandle == IntPtr.Zero)
                        continue;
                    ConversationView snapshot = Read(process.MainWindowHandle);
                    if (snapshot != null)
                        result.Add(snapshot);
                }
                catch (ElementNotAvailableException) { }
                catch (COMException) { }
                catch (InvalidOperationException) { }
            }
        }
        return result;
    }

    internal static ConversationView Read(IntPtr window)
    {
        AutomationElement root = AutomationElement.FromHandle(window);
        AutomationElementCollection documents;
        using (Cache().Activate())
        {
            documents = root.FindAll(TreeScope.Descendants, TypeIs(ControlType.Document));
        }

        foreach (AutomationElement document in documents)
        {
            string name = Name(document);
            string url = Value(document);
            string currentId = ReadConversationId(url);
            if (!IsAntigravityDocument(name, url))
                continue;
            var view = new ConversationView(window) { Id = currentId };
            view.ReadContents(document);
            return view;
        }
        return null;
    }

    private void ReadContents(AutomationElement document)
    {
        AutomationElementCollection elements;
        using (Cache().Activate())
        {
            elements = document.FindAll(TreeScope.Descendants, new OrCondition(
                TypeIs(ControlType.Text), TypeIs(ControlType.Button), TypeIs(ControlType.Hyperlink),
                TypeIs(ControlType.Edit), TypeIs(ControlType.ComboBox), TypeIs(ControlType.RadioButton),
                TypeIs(ControlType.CheckBox), TypeIs(ControlType.ListItem)));
        }

        int heading = -1;
        int lastTurn = -1;
        int error = -1;
        int retry = -1;
        int composerIndex = -1;
        int skip = -1;
        int submit = -1;
        int permission = -1;
        bool lastTurnIsAgent = false;
        var response = new StringBuilder();
        for (int i = 0; i < elements.Count; i++)
        {
            AutomationElement element = elements[i];
            string name = Name(element);
            ControlType type = element.Cached.ControlType;

            if (type == ControlType.Hyperlink && heading < 0 && !String.IsNullOrWhiteSpace(name))
            {
                string linkId = ReadConversationId(Value(element));
                if (linkId != null && !Links.ContainsKey(linkId))
                    Links.Add(linkId, new ConversationLink { Id = linkId, Title = name, Element = element });
            }

            if (type == ControlType.Button && name.StartsWith("Conversation: ", StringComparison.Ordinal))
            {
                heading = i;
                Title = name.Substring("Conversation: ".Length);
            }
            if (heading < 0)
                continue;

            if (Composer == null && (name == "You said" || name == "Agent said") && type == ControlType.Text)
            {
                if (lastTurnIsAgent && response.Length > 0) AgentMessages.Add(response.ToString().Trim());
                response.Clear();
                lastTurn = i;
                lastTurnIsAgent = name == "Agent said";
            }
            if (Composer == null && type == ControlType.Text && lastTurnIsAgent &&
                name != "Agent said" && name != "You said" && name != "Error ID:" &&
                !ErrorIdentifier.IsMatch(name) && name.IndexOf("baseline quota will refresh", StringComparison.OrdinalIgnoreCase) < 0)
                response.AppendLine(name);
            if (Composer == null && type == ControlType.Button)
            {
                if (name == "Skip") skip = i;
                if (name == "Submit") submit = i;
                if (name == "Allow once" || name == "Always allow" || name == "Proceed" ||
                    name == "Approve" || name == "Allow for this conversation" || name == "Deny")
                    permission = i;
            }
            if (Composer == null && name.StartsWith("Error ", StringComparison.Ordinal) && type == ControlType.Button)
                error = i;
            if (Composer == null && (name == "Retry" || name == "Resume" ||
                name == "Retry response" || name == "Resume task") &&
                type == ControlType.Button && element.Cached.IsEnabled)
                retry = i;
            if (Composer == null && type == ControlType.Text &&
                name.IndexOf("baseline quota will refresh", StringComparison.OrdinalIgnoreCase) >= 0)
                BaselineQuota = name;
            if (name == "Message input" && (type == ControlType.ComboBox || type == ControlType.Edit))
            {
                Composer = element;
                composerIndex = i;
                ComposerIdentified = true;
                bool placeholder = i + 1 < elements.Count &&
                    Name(elements[i + 1]) == "Ask anything, @ to mention, / for actions";
                Draft = ReadDraft(element, placeholder);
            }
            if (Composer != null && type == ControlType.Button)
            {
                if (name.StartsWith("Select model, current: ", StringComparison.Ordinal))
                    Model = name.Substring("Select model, current: ".Length);
                if (name == "Stop" || name == "Stop generating" || name == "Stop agent" || name == "Cancel generation")
                    Busy = true;
                if ((name == "Send message" || name == "Send") && element.Cached.IsEnabled)
                    Send = element;
                if (name == "Start Voice mode" || name == "Artifact Viewer" || name == "New tab")
                    break;
            }
        }
        if (lastTurnIsAgent && response.Length > 0) AgentMessages.Add(response.ToString().Trim());

        PermissionPrompt = permission > Math.Max(heading, lastTurn);
        if (skip > Math.Max(heading, lastTurn) && submit > skip && submit - skip <= 5 && composerIndex > submit)
        {
            QuestionCard = true;
            if (!PermissionPrompt)
                Question = FindQuestion(elements[skip], elements[submit], Id);
        }

        if (lastTurnIsAgent && !QuestionCard && !PermissionPrompt && !Busy && error <= lastTurn && composerIndex > lastTurn)
        {
            response.Clear();
            for (int i = lastTurn + 1; i < composerIndex; i++)
            {
                if (Name(elements[i]) == "Copy" && elements[i].Cached.ControlType == ControlType.Button)
                    break;
                if (elements[i].Cached.ControlType == ControlType.Text)
                    response.AppendLine(Name(elements[i]));
            }
            string text = response.ToString();
            LatestAgentText = text.Trim();
            if (QuestionPolicy.IsQuestion(text))
                RemoteQuestionKey = "question:" + QuestionPolicy.Key(text);
            if (QuestionPolicy.IsTextQuestion(text))
            {
                TextQuestionKey = QuestionPolicy.Key(text);
                RemoteRecommendation = true;
            }
        }

        if (error <= lastTurn || !lastTurnIsAgent || !ComposerIdentified)
            return;

        string errorText = Name(elements[error]);
        if (!QuotaError.IsMatch(errorText))
            return;
        RelativeQuota = errorText;
        ErrorKey = errorText;
        for (int i = error + 1; i < Math.Min(error + 10, elements.Count); i++)
        {
            string name = Name(elements[i]);
            if (ErrorIdentifier.IsMatch(name))
            {
                ErrorKey = name;
                break;
            }
        }
        if (retry > error)
            Retry = elements[retry];
    }

    private static NativeQuestion FindQuestion(AutomationElement skip, AutomationElement submit, string id)
    {
        AutomationElement parent = skip;
        for (int level = 0; level < 5; level++)
        {
            parent = TreeWalker.ControlViewWalker.GetParent(parent);
            if (parent == null || parent.Current.ControlType == ControlType.Document)
                return null;
            AutomationElementCollection items;
            using (Cache().Activate())
                items = parent.FindAll(TreeScope.Descendants, new OrCondition(
                    TypeIs(ControlType.Button), TypeIs(ControlType.RadioButton), TypeIs(ControlType.CheckBox),
                    TypeIs(ControlType.ListItem), TypeIs(ControlType.Text), TypeIs(ControlType.Edit)));
            if (items.Count > 65)
                return null;
            if (!items.Cast<AutomationElement>().Any(item => item.Equals(submit)))
                continue;
            string card = String.Join("\n", items.Cast<AutomationElement>().Select(Name));
            if (card.IndexOf("Other", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (QuestionPolicy.IsSensitive(card))
                return null;
            var controls = items.Cast<AutomationElement>().Where(item => item.Cached.ControlType != ControlType.Text &&
                item.Cached.ControlType != ControlType.Edit).ToList();
            var options = controls.Where(item => QuestionPolicy.IsRecommendation(Name(item))).ToList();
            if (options.Count == 0)
            {
                var labels = items.Cast<AutomationElement>().Where(item =>
                    item.Cached.ControlType == ControlType.Text && QuestionPolicy.IsRecommendation(Name(item)));
                foreach (AutomationElement label in labels)
                {
                    var option = TreeWalker.ControlViewWalker.GetParent(label);
                    while (option != null && !option.Equals(parent) && !controls.Contains(option))
                        option = TreeWalker.ControlViewWalker.GetParent(option);
                    if (option != null && !option.Equals(parent) && !options.Contains(option))
                        options.Add(option);
                }
            }
            AutomationElement recommended = options.Count == 1 ? options[0] : null;
            var other = items.Cast<AutomationElement>().FirstOrDefault(item =>
                item.Cached.ControlType == ControlType.Edit && Name(item).IndexOf("Other", StringComparison.OrdinalIgnoreCase) >= 0);
            if (controls.Any(item => !item.Equals(recommended) && DesktopAction.IsSelected(item)))
                recommended = null;
            return new NativeQuestion { Key = QuestionPolicy.Key(id + "\n" + card),
                Text = card, OptionLabel = recommended == null ? null : recommended.Current.Name,
                Other = other, Option = recommended, Submit = submit,
                Selected = recommended != null && DesktopAction.IsSelected(recommended) };
        }
        return null;
    }

    private static bool IsEmptyDraft(string value, bool placeholder)
    {
        if (value == null)
            return false;
        value = value.Trim().Trim('\u200b', '\u200c', '\u200d', '\ufeff', '\ufffc', '\u00a0').Trim();
        return value.Length == 0 || placeholder &&
            (value == "Ask anything, @ to mention, / for actions" || value == "Message input");
    }

    private static string ReadDraft(AutomationElement element, bool placeholder)
    {
        string value = element.GetCachedPropertyValue(ValuePattern.ValueProperty, true) as string;
        if (value != null && !IsEmptyDraft(value, placeholder))
            return value;
        object available;
        if (element.TryGetCurrentPattern(TextPattern.Pattern, out available))
        {
            string text = ((TextPattern)available).DocumentRange.GetText(-1);
            if (text != null && !IsEmptyDraft(text, placeholder))
                return text.Trim();
            if (text != null)
                return String.Empty;
        }
        return value == null && !placeholder ? null : String.Empty;
    }

    private static CacheRequest Cache()
    {
        var request = new CacheRequest();
        request.Add(AutomationElement.NameProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        request.Add(AutomationElement.IsEnabledProperty);
        request.Add(ValuePattern.ValueProperty);
        return request;
    }

    private static PropertyCondition TypeIs(ControlType type)
    {
        return new PropertyCondition(AutomationElement.ControlTypeProperty, type);
    }

    private static string Name(AutomationElement element)
    {
        return element.Cached.Name ?? String.Empty;
    }

    private static string Value(AutomationElement element)
    {
        return element.GetCachedPropertyValue(ValuePattern.ValueProperty, true) as string ?? String.Empty;
    }

    private static string ReadConversationId(string url)
    {
        Match match = ConversationRoute.Match(url ?? String.Empty);
        return match.Success ? match.Groups["id"].Value.ToLowerInvariant() : null;
    }

    private static bool IsAntigravityDocument(string name, string url)
    {
        Uri location;
        return Uri.TryCreate(url, UriKind.Absolute, out location) && location.IsLoopback &&
            (location.Scheme == "https" || location.Scheme == "http") &&
            (name == "Antigravity" || name.EndsWith(" - Antigravity", StringComparison.Ordinal));
    }
}

internal static class DesktopAction
{
    internal const string ContinueText = "Continue";

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        internal uint Size, Tick;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    internal static bool UserIsIdle()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
        return GetLastInputInfo(ref info) && unchecked((uint)Environment.TickCount - info.Tick) >= 45000;
    }

    internal static void BringForward(IntPtr window)
    {
        if (IsIconic(window))
            ShowWindowAsync(window, 9);
        SetForegroundWindow(window);
    }

    internal static bool Invoke(AutomationElement element)
    {
        object pattern;
        if (element == null || !element.Current.IsEnabled ||
            !element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
            return false;
        ((InvokePattern)pattern).Invoke();
        return true;
    }

    internal static bool OpenConversation(ConversationView view, string id)
    {
        ConversationLink link;
        if (view == null || !view.Links.TryGetValue(id, out link))
            return false;
        if (Invoke(link.Element))
            return true;
        if (GetForegroundWindow() != view.Window)
        {
            if (!UserIsIdle())
                return false;
            BringForward(view.Window);
        }
        return PressFocused(link.Element, view.Window, "{ENTER}");
    }

    internal static bool IsSelected(AutomationElement element)
    {
        object pattern;
        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
            return ((SelectionItemPattern)pattern).Current.IsSelected;
        return element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern) &&
            ((TogglePattern)pattern).Current.ToggleState == ToggleState.On;
    }

    internal static bool Select(AutomationElement element)
    {
        object pattern;
        if (element == null || !element.Current.IsEnabled)
            return false;
        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
        {
            ((SelectionItemPattern)pattern).Select();
            return true;
        }
        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
        {
            ((TogglePattern)pattern).Toggle();
            return true;
        }
        return Invoke(element);
    }

    internal static bool EnterMessage(ConversationView view, string message)
    {
        if (view.Composer == null || !view.Composer.Current.IsEnabled ||
            view.Draft != String.Empty)
            return false;
        object pattern;
        if (view.Composer.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
        {
            var value = (ValuePattern)pattern;
            if (!value.Current.IsReadOnly)
            {
                try
                {
                    value.SetValue(message);
                    ConversationView verified = ConversationView.Read(view.Window);
                    if (verified != null && verified.Id == view.Id && verified.Draft == message)
                        return true;
                    if (verified == null || verified.Id != view.Id || verified.Draft != String.Empty)
                        return false;
                    view = verified;
                }
                catch (InvalidOperationException) { }
            }
        }
        if (GetForegroundWindow() != view.Window)
        {
            if (!UserIsIdle())
                return false;
            BringForward(view.Window);
        }
        return TypeFocused(view.Composer, view.Window, message);
    }

    internal static bool FillOther(AutomationElement other, string message)
    {
        object pattern;
        if (other == null || !other.Current.IsEnabled || !other.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
            return false;
        var value = (ValuePattern)pattern;
        if (value.Current.IsReadOnly || !String.IsNullOrWhiteSpace(value.Current.Value))
            return false;
        value.SetValue(message);
        return value.Current.Value == message;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput
    {
        internal uint Type;
        internal uint Padding;
        internal ushort VirtualKey, Scan;
        internal uint Flags, Time, Padding2;
        internal UIntPtr Extra;
        private readonly ulong UnionPadding;

        internal KeyInput(char character, uint flags)
        {
            Type = 1;
            Padding = Padding2 = Time = 0;
            VirtualKey = 0;
            Scan = character;
            Flags = flags;
            Extra = UIntPtr.Zero;
            UnionPadding = 0;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, KeyInput[] inputs, int inputSize);

    private static bool TypeFocused(AutomationElement element, IntPtr window, string text)
    {
        if (!Focus(element, window))
            return false;
        var events = new KeyInput[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
        {
            // A line feed encoded as a Unicode key is text, not the Enter accelerator.
            events[i * 2] = new KeyInput(text[i], 4);
            events[i * 2 + 1] = new KeyInput(text[i], 6);
        }
        return SendInput((uint)events.Length, events, Marshal.SizeOf(typeof(KeyInput))) == (uint)events.Length;
    }

    internal static bool SubmitMessage(ConversationView view)
    {
        return Invoke(view.Send) || PressFocused(view.Composer, view.Window, "{ENTER}");
    }

    private static bool PressFocused(AutomationElement element, IntPtr window, string keys)
    {
        if (!Focus(element, window))
            return false;
        SendKeys.SendWait(keys);
        return true;
    }

    private static bool Focus(AutomationElement element, IntPtr window)
    {
        if (GetForegroundWindow() != window)
            return false;
        element.SetFocus();
        Thread.Sleep(150);
        AutomationElement focused = AutomationElement.FocusedElement;
        return focused != null && element.Equals(focused) && GetForegroundWindow() == window;
    }
}
