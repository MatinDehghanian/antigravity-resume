# Antigravity Resume

A Windows and macOS companion for the Google Antigravity desktop app. Select one or more conversations, then monitor quota deadlines and resume interrupted work in the same conversations.

## Use

1. Open the Antigravity desktop app and leave the project sidebar available. On macOS, use the app’s **Accessibility** button and grant access in System Settings.
2. Select **پایش** next to each conversation to watch. The app lists the current conversation and those visible in Antigravity’s sidebar. Open older conversations in Antigravity to add them to the list.
3. Optionally select **پاسخ خودکار** for each watched conversation. For a question card with one clearly marked recommendation, the app selects and submits it. For a plain-text question with an explicit recommendation, it asks the agent to follow its recommendation and continue.

The timer uses the reset time shown by Antigravity. After the reset, the companion prefers the native **Retry** action and uses **Continue** in an empty composer when needed. It verifies the conversation ID and model before resuming. Approval requests are left in Antigravity for manual review.

Keep Antigravity and the companion running in an unlocked desktop session. The companion inspects selected chats in turn and waits until you are idle before changing the conversation in a foreground Antigravity window. Changes in Antigravity’s accessibility labels may require an update to the companion.

## Download and build

Download the Windows executable or macOS app from a successful run under **Actions**. The macOS build uses an ad-hoc signature. It targets macOS 13 or later on Apple silicon and Intel. You can also build from source on your Mac.

~~~powershell
# Windows x64, with .NET Framework 4.x
.\windows\build.ps1 -Test
~~~

~~~bash
# macOS, with Xcode and its command-line tools selected
bash macos/build.sh
~~~

The macOS build writes the app and a ZIP to macos/dist/. Both versions store watch preferences and deduplication state locally. The repository and CI artifacts contain source code and built binaries.
