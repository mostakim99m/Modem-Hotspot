Modem Hotspot - portable version
================================

1. Unzip this folder to a place where it will stay (for example C:\Tools\ModemHotspot).
   Keep WinDivert.dll and WinDivert64.sys next to ModemHotspot.exe: they make speed limits
   and blocking work.
2. Run ModemHotspot.exe and accept the administrator prompt.
3. Choose where the internet comes from, set the WiFi name and password, and press the
   power button.

"Start with Windows" in Settings creates a scheduled task that points to this folder;
turn it off before moving or deleting the folder.

Settings are kept in %AppData%\ModemHotspot.ini.
WinDivert is free software under the LGPL v3 (see WinDivert-LICENSE.txt).

Developed by Mostakim Alam
