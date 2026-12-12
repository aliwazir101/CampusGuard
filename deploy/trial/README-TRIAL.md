# CampusGuard trial - how to run it

This kit runs a two-day CampusGuard trial on one Windows PC: face recognition
only, one or two cameras, no internet. The dashboard opens only on that PC.
Everything the trial stores stays in one folder, and `Remove-Trial.ps1` deletes
that folder and gives you a written deletion confirmation.

The kit holds no password, key, database or picture. The keys and the first
administrator password are created on the trial PC when you install.

## What you need

- A PC with Windows 10 or 11, 64-bit, and a Windows account with administrator
  rights. .NET does not need to be installed.
- At least 20 GB free on an internal disk. 4 or more CPU cores and 8 GB of
  memory are recommended. Install warns about less but does not stop.
- For each camera: its brand (Dahua, CP Plus or Hikvision), its IP address (or
  RTSP address) and a read-only user name and password from the mall.
- The signed consent forms, and the photos of those people on a USB stick.
- Windows "N" editions lack Media Foundation. Install says so. Add the Media
  Feature Pack (Settings > Apps > Optional features), restart, and install again.
- If the PC runs the KUST pilot, stop the pilot first: the trial will not start
  while another CampusGuard program is running.

## 1. Open one PowerShell window as administrator

Use this one window for everything below (Install, Start, Check, Stop, Remove).

1. Plug in the USB drive with the kit.
2. Press Start, type `PowerShell`, right-click **Windows PowerShell** and choose
   **Run as administrator**.
3. Allow the kit's scripts in this window only:

       Set-ExecutionPolicy -Scope Process Bypass

   Answer `Y`. This applies only to this window.

4. Go to the kit (use your USB drive's letter):

       cd E:\CampusGuardTrial-kit

Keep the window open (minimising is fine). Closing it does **not** stop
CampusGuard; the programs keep running in the background until `Stop-Trial.ps1`
or a restart. If you close it by mistake, open a new PowerShell as
administrator, as the same Windows user, go to the trial folder and carry on there.

## 2. Install

    .\Install-Trial.ps1

- It checks the PC first and lists every problem. If a check fails, nothing on
  the PC was changed: fix the problem and run it again.
- The trial folder is `<the internal drive with the most free space>:\CampusGuardTrial`.
  To choose another folder: `.\Install-Trial.ps1 -TrialRoot D:\CampusGuardTrial`.
- The dashboard uses port 5210. If Install says the port is in use, add
  `-Port 5211`.
- To show the mall's name in the menu: `.\Install-Trial.ps1 -SiteName "Mall name"`.
- It asks whether to turn off sleep while the PC is plugged in. Answer `Y` for
  the trial. `Remove-Trial.ps1` puts the old setting back.
- At the end it prints the trial folder and the next commands.

If Install stops halfway, remove what it made, then install again:

    .\Remove-Trial.ps1 -TrialRoot C:\CampusGuardTrial

## 3. Start

    cd C:\CampusGuardTrial
    .\Start-Trial.ps1

This takes up to a minute and ends with "CampusGuard is running." If it says
"CampusGuard did not start properly", run `.\Check-Trial.ps1`. It shows what is
running and the reason ("Last start problem").

## 4. First sign-in and new password

1. Open Microsoft Edge in an **InPrivate** window (Ctrl+Shift+N), so that no
   photo stays in the browser's cache, and go to http://localhost:5210.
2. User name: `admin`. The one-time password is in a file. Open it with
   Notepad from the administrator window:

       notepad C:\CampusGuardTrial\secrets\initial-admin\initial-admin-password.txt

   Type the password into the sign-in page and close Notepad without saving
   a copy anywhere.
3. The dashboard asks for a new password: 12 to 128 characters, not the user
   name. The one-time file is deleted when you change it. Keep the new password
   with the team, not on the PC.

## 5. Add a camera

1. Open the **Cameras** page (http://localhost:5210/cameras) and press
   **+ Add camera**.
2. Name: as people call the place, for example `Mall entrance`.
3. Connection: **Network camera**.
4. Brand: **Dahua**, **CP Plus** or **Hikvision**, as printed on the camera or
   its box. Choose the brand, not **Not sure**, whenever you know it, and
   always when the camera may not answer: with Not sure the dashboard tries
   the Dahua / CP Plus address and then the Hikvision one, and each try takes
   about 30 seconds when the camera does not answer.
5. IP address: the camera's IP address (four numbers with dots).
   Channel: `1` for a camera on its own; for a camera connected through a
   recorder, its channel number on the recorder.
   Stream: **Main, best for faces**.
   The dashboard builds the camera's address from these and shows it under
   the fields. The RTSP port (554) is under **More settings**; change it only
   if the mall says so.
6. Account and Password: the mall's read-only account. Type the password
   **only here, in the dashboard**: never in a file, a script, a chat or an
   email. The dashboard stores it encrypted and never shows it again.
7. Watches for: **Faces**. Building and Floor or zone: where the camera is,
   for example `Main mall` and `Ground floor`.
8. Press **Test connection** and wait for the result. Then press **Save
   camera**. A new camera is saved only after a passed test (Save tests it
   again if you changed the connection).

- **Find on network** (next to the IP address) asks the camera for its
  address. If the camera does not answer that search, the dashboard fills
  in the chosen brand's usual address and says so; with Not sure it tries
  both addresses and names the brand that worked.
- If the camera uses another address, press **Type the full address
  instead** and paste its RTSP address **without** the user name and
  password in it.
- If the result says the camera refused the account or password, check them
  before you try again: Dahua cameras lock the account for a few minutes
  after several wrong passwords.

The recognition program checks the camera list every 3 seconds. A new,
changed or turned-off camera takes effect without a restart. Within about a
minute, `.\Check-Trial.ps1` should show "Cameras online: 1 of 1 enabled".

## 6. Enrol people from the consent forms

Only people who signed a consent form.

1. Open the **People** page (http://localhost:5210/persons) and press
   **+ Add person**.
2. Face photos: press **+ Add photo** and choose up to 5 clear, front-facing
   photos, one face per photo (JPG, PNG or BMP, 10 MB at most each). Choose
   them straight from the USB stick; do not copy them onto the PC.
   Remove-Trial cannot clean files outside the trial folder.
3. Each photo is checked at once. It reads **Face found**, or says what is
   wrong (for example no clear face) and what to do: press **Take out** under
   that photo and choose a better one. If a photo looks like someone already
   enrolled, the form says so: check the photos by eye and do not enrol the
   same person twice.
4. Full name, and ID number (for example the consent form number). Type:
   **Staff** for the mall's staff (the form opens on it), **Visitor** for
   anyone else. Category: **Normal**. Valid until is set to 4 years from
   today.
5. Press **Save**. To add more photos later, choose the person on the People
   page and press **Add photos** in the panel on the right.

## 7. Add camera photos

When a person with a consent form walks past a camera and is not recognised,
their face appears on the **Unknown faces** page (http://localhost:5210/unknowns).

- Choose the face and press **Enrol as a new person**. The Add person form
  opens with that camera photo as the first photo. Fill in the details from
  the consent form as in section 6 and press **Save**.
- **Same as someone on record** links the sighting to someone already
  enrolled. It does not add the photo; add photos with **Add photos** on the
  People page.
- Faces of people without a consent form: **Dismiss** them (tick several and
  press **Dismiss selected**).

Watch the results on **Live** (http://localhost:5210/live) and **Camera
sightings** (http://localhost:5210/camera-matches).

## 8. Check, stop, start again

    .\Check-Trial.ps1

It shows whether the dashboard answers, both programs, the recognition
heartbeat, cameras online, people enrolled, today's recognised and unknown
sightings (numbers only), CPU load, free memory and free disk space. It
changes nothing. Run it in the administrator window: a normal window may not
see the programs that Start-Trial started.

At the end of a day, in the administrator window:

    .\Stop-Trial.ps1

Next morning: `.\Start-Trial.ps1`. A restart or sign-out of Windows also stops
CampusGuard; start it again with `.\Start-Trial.ps1`.

## 9. Remove everything (within 24 hours of the end)

1. Close the browser windows and any Notepad or File Explorer window that
   shows the trial folder.
2. In the administrator window:

       cd \
       & 'C:\CampusGuardTrial\Remove-Trial.ps1'

   or, from the kit: `.\Remove-Trial.ps1 -TrialRoot C:\CampusGuardTrial`.
3. Type `DELETE` (capital letters). It stops the programs, deletes the whole
   trial folder (programs, settings, keys, database, photos, snapshots, logs),
   restores the power settings and checks that nothing is left.
4. It prints a deletion confirmation (date and time, computer name, folder,
   number of files, total size; no names or pictures) and saves it on the
   Desktop. To save it on the USB stick instead: add `-ReceiptFolder E:\`.
   Give a copy to the mall.
5. If you copied the kit onto the PC, delete that copy too. It holds no data or
   secrets.

If it says "Removal is NOT complete", close every window that uses the folder
and run it again. If that fails too, restart the PC and run it once more.

## Keeping it safe at the mall

- Place the screen so the public cannot see it. Press **Win+L** whenever you
  step away. The sign-in page shows only the system status.
- Use the dashboard only in an InPrivate window.
- Do not download or export anything (reports, CSV files, photos) on the
  mall PC. The Downloads folder is outside the trial folder, and Remove-Trial
  cannot clean it.
- If Windows Firewall asks about CampusGuard, do **not** allow it (press
  Cancel). The trial needs no firewall opening: the dashboard is for this PC
  only.
- Use the same Windows user for Install, Start, Stop and Remove.
- Remote Desktop: disconnecting is fine; signing out stops CampusGuard.
- What the trial does not do: it records no video (event clips are off), it
  sends nothing over the internet and no email, and nobody else on the network
  can open the dashboard. Face snapshots stay in the trial folder until
  Remove-Trial deletes it.

## If a camera is offline

`Check-Trial.ps1` shows "Cameras online: 0 of 1 enabled", or the Cameras page
shows the camera as offline.

1. Check the camera's cable and power, and that the PC is on the camera's
   network. From the PowerShell window:

       Test-NetConnection 192.168.1.108 -Port 554

   (with the camera's address). `TcpTestSucceeded : True` means the PC
   reaches the camera.
2. On the Cameras page, check the address and the read-only account.
   Corrections take effect within seconds, without a restart.
3. Dahua cameras lock the account for a few minutes after several wrong
   passwords. Wait 5 minutes before trying again, and do not retry in a loop.
4. If it still does not come back within a few minutes: `.\Stop-Trial.ps1`,
   then `.\Start-Trial.ps1`.

## If recognition is slow

- Run `.\Check-Trial.ps1`. A CPU load above about 85 % means the PC is too busy:
  close other programs, and if two cameras run, turn one off on the Cameras page
  (the ... button on its row, then **Turn off**).
- Faces must be large and clear enough: point the camera at a place where
  people walk towards it, in good light, close enough that a face fills a
  reasonable part of the picture.
- Enrol 3 to 5 good photos per person; a camera photo (section 7) helps the
  most.
- If it stays slow: `.\Stop-Trial.ps1`, then `.\Start-Trial.ps1`.

## If something else goes wrong

- `.\Check-Trial.ps1` shows the last start problem.
- The programs' logs are in `C:\CampusGuardTrial\data\Logs`. They can contain
  the names of recognised people: read them on the PC only, do not copy them.
- If the administrator password is lost, there is no reset in the kit: remove
  the trial and install it again (the enrolled people are lost).
