# Agent Resume

Monitor Antigravity’s shared quota reset and keep the conversations you choose moving. The Bootstrap dashboard and Telegram bot switch between Antigravity and Codex conversations.

## Desktop setup

Open the Windows app or the macOS app and start Antigravity. On macOS, grant Accessibility access from the desktop app. Select **Watch** next to conversations that should resume when the quota resets. The shared clock applies to all watched Antigravity conversations. The app checks the original conversation and model before using **Retry** or sending **Continue**.

Keep Antigravity and the companion running in an unlocked desktop session, with the Antigravity sidebar available. Conversations in the sidebar can be selected. To discover an older conversation, open it in Antigravity first. Background conversation checks can take longer while you are actively using Antigravity.

## Remote Control and Telegram

1. Install Node.js 22 or later. Extract the Remote Control ZIP and run **npm start** in the extracted folder. When running from the repository, run **npm ci** once inside **remote/** before **npm start**.
2. Click **Remote Control** in the desktop app or open the localhost URL printed by the service. In the dashboard, open **Set up Telegram**, enter your BotFather token and your numeric Telegram user ID, then send **/start** to your bot in a private chat. Dashboard credentials are held in memory. Put them into your local **remote/.env** file if the bot should reconnect after a restart.
3. Use **Share** to opt a conversation into Telegram. Choose **Auto-answer** for conversations that may follow the agent’s explicit recommendation after a five-minute wait. The wait begins after the bot delivers the question. A reply or button press takes precedence for that question.
4. In Telegram, use **/agents** to switch between Antigravity and Codex, **/chats** to select a conversation or change sharing and auto-answer, and **/status** to see the connection status and quota reset. Reply directly to a forwarded message to address its conversation. A regular message or **/reply** goes to the selected shared conversation.

The bot forwards new assistant messages from explicitly shared conversations and places available answer choices beneath each forwarded question. It skips past Antigravity messages on first share. The Antigravity bridge reads text exposed by the app’s accessibility interface, so rich attachments and transient UI controls may require the desktop. Depending on the question card, some write-in fields also require the desktop. Permission and review prompts stay in the agent interface.

Telegram is an external service. Share only conversations whose contents you want sent to your private Telegram chat. Bot updates are accepted only from the configured user in a private chat. The dashboard listens on loopback, and the dashboard URL includes a local session key. Keep bot credentials and the dashboard URL private.

## Codex connection

Use the official Codex CLI from your PATH or set **CODEX_BIN** to its executable. The default **CODEX_TRANSPORT=auto** tries **codex app-server proxy** and falls back to read-only relay of new persisted assistant messages when the shared socket is unavailable. Use **CODEX_SOCKET** to select a specific running App Server socket. Set **CODEX_TRANSPORT=proxy** to require the shared server. Live questions and replies are available for threads managed by the connected server.

For a separate bridge-managed server, set **CODEX_TRANSPORT=stdio** before starting Remote Control. This can continue saved threads when you send a reply. Active turns on another App Server are visible only through that server’s connection, so use the shared socket when you want to follow those turns. Codex question cards are available when the connected App Server sends a supported user-input request. Keep Codex itself signed in.

[Codex App Server](https://learn.chatgpt.com/docs/app-server) · [Telegram Bot API](https://core.telegram.org/bots/api) · [Bootstrap](https://getbootstrap.com/docs/5.3/)

## Build and test

~~~powershell
.\windows\build.ps1 -Test
~~~

~~~bash
bash macos/build.sh
cd remote
npm ci
npm test
~~~

The macOS build writes a universal app and ZIP to **macos/dist/** for macOS 13 or later. Builds for both platforms and the Remote Control ZIP are also available from successful runs under **Actions**.
