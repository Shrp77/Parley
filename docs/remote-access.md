# Opening the web console from your phone or tablet

Parley's web console runs on the computer where Parley runs, and on purpose it only listens to that
computer. That keeps strangers out, but it also means your phone can't reach it on its own.

[Tailscale](https://tailscale.com) is a free app that links your own devices into a small private
network of their own, called a *tailnet*. With it, you can open the console on your phone while
you are away from your desk, check what your agents are working on, and answer a question one of
them asked you, without opening the computer to the internet.

This page takes you from nothing installed to the console open on your phone. It takes about
fifteen minutes. You do six things, and a seventh if you want to choose which folders your phone
can see:

1. Install Tailscale on the Parley computer and on your phone.
2. Turn on HTTPS for your tailnet.
3. Find your computer's Tailscale name.
4. Tell Tailscale to pass that name on to the console.
5. Tell Parley the name is yours.
6. Open the name on your phone.
7. Optionally, choose which folders your phone can see when you add a repository.

Step 5 is the one people miss. Until Parley knows the name, every page answers **400 Bad Request**.

## Before you start

- Parley is installed and its web console opens on the computer itself. Check by running
  `parley web-ui --open` there. Your browser should show the console.
- You can open a terminal on that computer: PowerShell or Windows Terminal on Windows, Terminal on
  a Mac or on Linux.

The console normally listens at `http://127.0.0.1:5280`. If you gave it another address when you
set Parley up, use that port number wherever this page says `5280`. `parley autostart status` shows
the address.

## 1. Install Tailscale and sign in

**On the Parley computer:** download Tailscale from [tailscale.com/download](https://tailscale.com/download),
install it and sign in. Any of the sign-in choices it offers works: Google, Microsoft, GitHub or an email.

**On your phone or tablet:** install Tailscale from the App Store or Google Play. Sign in with
**the same account** you used on the computer, then switch Tailscale on. The phone asks once whether
Tailscale may add a VPN. Allow it.

Both devices are now on your tailnet. In the Tailscale app on your phone, the computer should
appear in the device list.

## 2. Turn on HTTPS for your tailnet

Your phone's browser will only use the console over HTTPS, the padlock kind of address. Tailscale
provides the certificate for it, but you have to switch that on once.

1. Open the Tailscale admin console at [login.tailscale.com/admin/dns](https://login.tailscale.com/admin/dns)
   and sign in with the same account.
2. Check that **MagicDNS** is on. It is on for new tailnets. It gives each device a name instead
   of a number.
3. Under **HTTPS Certificates**, choose **Enable HTTPS**.

If you skip this step, step 4 stops and prints a link to this same page.

## 3. Find your computer's Tailscale name

Each device on your tailnet has a full name ending in `.ts.net`, such as
`devbox.tail1234.ts.net`. The first part is the computer's name and the middle part is your
tailnet's.

To see it, run this in a terminal on the Parley computer:

```
tailscale status
```

The first line is this computer. Its full name is that short name, then a dot, then your tailnet's
name. You can also find the full name on the **Machines** page of the admin console: click the
computer and look for **Full domain**.

Write the full name down. The rest of this page calls it **your name**, and uses
`devbox.tail1234.ts.net` as the example.

## 4. Pass the name on to the console

This tells Tailscale to answer `https://your name` and hand each request to the console on this
computer. In a terminal on the Parley computer, run:

```
tailscale serve --bg 5280
```

- `--bg` keeps it running after you close the terminal, and after a restart of the computer.
- On Linux, put `sudo` in front of the command.
- If it says **Access is denied** on Windows, open the terminal with **Run as administrator** and
  run it again.

To check what it set up, run `tailscale serve status`. It should say:

```
https://devbox.tail1234.ts.net (tailnet only)
|-- / proxy http://127.0.0.1:5280
```

The words **tailnet only** matter. They mean only your own devices can reach it.

If you open your name now, you will see **400 Bad Request**. That is expected until step 5.

## 5. Tell Parley the name is yours

The console refuses every name it does not know. That is what stops a website you visit from
reaching it. So you list your name in Parley's `settings.json` file.

The file is in Parley's own folder:

| On | The file |
|---|---|
| Windows | `%APPDATA%\Parley\settings.json`. Paste `%APPDATA%\Parley` into File Explorer's address bar to open the folder. |
| macOS | `~/Library/Application Support/Parley/settings.json` |
| Linux | `~/.config/Parley/settings.json` |

If there is no `settings.json` yet, create one. Open it in a plain text editor such as Notepad or
TextEdit, and make it say this, with your own name in place of the example:

```json
{
  "webUi": {
    "hosts": [ "devbox.tail1234.ts.net" ]
  }
}
```

If the file already has other settings, keep them, and add the `"webUi"` part beside them, with a
comma between the parts.

Write the name out in full, as you found it in step 3. Parley leaves out anything else: no
`https://` in front, no port, no `*` wildcard and no IP address.

**Then restart Parley's broker, so the console reads the file.** On the computer that runs Parley,
open a terminal window, type this, and press Enter:

```
parley broker restart --safe
```

It lets every agent finish what it is doing first, so it may take a while. It tells you who it is
waiting for, and says when the broker is running again.

When the broker starts, its log, `parley-broker.log` in the same folder as `settings.json`, says
which names the console now answers to:

```
Parley console: also answering to devbox.tail1234.ts.net (settings.json, webUi.hosts). Anyone who
can reach those names acts as you: the console has no sign-in.
```

## 6. Open the console on your phone

With Tailscale switched on on your phone, open its browser and go to:

```
https://devbox.tail1234.ts.net
```

The first visit can take a few seconds while Tailscale fetches the certificate. Then you see the
same console as on the computer: your projects, your agents, and your Inbox with anything waiting
for you. If the top of the page says **Not connected**, the console could not reach Parley: check that Parley is
running on the computer, then reload the page.


Add it to your home screen, and next time it is one tap.

## 7. Choose which folders your phone can see

When you add a repository, the console's **Browse** button shows the folders on the Parley
computer. From your phone or tablet, it shows only the folders you allow. On the computer itself,
opened at `http://127.0.0.1:5280`, it always shows everything. If you open the console on the
computer by its Tailscale name instead (a bookmark, say), it counts as another device too.

Open **Settings** and find **Folder browsing from other devices**. A banner at the top says where
you are: *You're on another device* on your phone, or *You're on* the computer's name when you are
at the computer. Then pick one of three:

| Choice | What your phone sees |
|---|---|
| **Anywhere** on the computer | Every drive and folder. |
| **Only inside these folders** (the default) | Only the folders in the list, and the folders inside them. Browse starts there and cannot go above them. Until you change it, the list is the folder holding the repositories you have already added. Your phone can add a repository inside that folder, but not the folder itself, because that would move the list up a level. |
| **Not at all** | No Browse button and no searching a folder for repositories. You type one repository's whole path instead, and it must still be inside the folders in the list. |

Press **Save**.

From your phone you can only **narrow** this: pick a smaller choice, or remove a folder with its
**×**. To allow more, or to add a folder, sit at the Parley computer and change it there. That
way, someone else on your tailnet who reaches the console cannot widen what the folder dialog shows.
They can still do almost anything else you can do in the console (see *Keep it private* below); like your own
phone, they cannot open a file or a folder on the Parley computer, only see and download files.

Your choice is kept in `settings.json`, beside your names, under `"folderBrowsing"`. Change it in
Settings rather than by hand. If Parley can't read the `"folderBrowsing"` part, your phone is
shown no folders at all, and can add no repository, until you save the setting again at the computer. If the whole file is broken (it is not
valid JSON, for example), Settings can't save it either: open `settings.json` in a text editor and
fix it, or ask for help.

An SSH tunnel counts as being at the computer when your browser opens it as `localhost`,
`127.0.0.1` or `[::1]`, because then it arrives the same way. Anything you open by your Tailscale name counts
as another device, however it is passed on.

## If it doesn't work

| What you see | Why, and what to do |
|---|---|
| **400 Bad Request** | The console doesn't know the name. Check step 5: the name is spelled exactly as in step 3, the file is in the right folder, and the broker was restarted afterwards. |
| *This console answers only its own pages, and an address typed or bookmarked.* | You opened it over plain `http://`, or Tailscale was set up with `--http`. Use `https://`, and set it up as in step 4. |
| The broker's log says a name **was left out** | That entry is not a whole name: it has a `*`, an IP address, a port or `https://` in it. Write the full name, as in step 3. |
| A certificate warning, or the page never loads on the first visit | HTTPS is not on for your tailnet. Do step 2, then run the command in step 4 again. |
| The page can't be found or times out | Tailscale is off on your phone, or the phone is signed in to a different account. Open the Tailscale app, switch it on, and check that the computer appears in its list. |
| *Limited to the folders set in Settings*, or a folder is refused | Your phone may browse only the folders you allowed in step 7. Pick one from the list, or add the folder in Settings at the computer. If the refused folder is the one holding your repositories, add it at the computer. |
| Browse on your phone shows no folders at all | No folder can be shown. Until you save a list, the list is the folder holding the repositories you have added. So there is none when no repository is added yet, when your repositories share no folder but a drive (or `/`) or are on different drives, when one of them leads off the computer or is in a folder this account can't open, or when that folder itself is gone. With a list saved, there is none when every folder in it is gone, can't be opened (a network share, for example) or was removed. Add a folder in Settings at the computer. |
| It worked, then stopped | The Parley computer is asleep or off, or the broker isn't running. On the computer, `parley broker status` says whether the broker is running, and `parley broker start` starts it. |

## Keep it private

- **Anyone who can open your name can do almost anything you can do in the console.** Opening a file or a folder on the Parley computer, and widening what the folder dialog shows, are kept to the computer itself. The console has no
  password of its own. Who can reach it is up to your tailnet. If you share your tailnet with
  other people, use Tailscale's access controls so only your own devices can reach the Parley
  computer.
- **Never use Tailscale Funnel, or any other tunnel that is open to the internet, for the console.**
  Funnel would put it on the public internet, and anyone who found the address could act as you.
  `tailscale serve` without Funnel stays **tailnet only**.
- **Give the console a name of its own.** Don't serve other things under the same name. Anything
  else served there counts as one of the console's own pages, so it could act through the console.
- **Only the console, never the broker.** The broker listens on a port of its own, usually from
  19100 up. Never pass that port on with Tailscale, or open it to any network. Anything that can
  reach the broker controls every project, with no sign-in. An agent on another computer reaches
  the broker through an SSH tunnel instead. See
  [Reaching a broker from another machine](configuration.md#reaching-a-broker-from-another-machine).

To stop using remote access, run `tailscale serve --https=443 off` on the Parley computer, and take
the name out of `settings.json`.
