# NAS

NAS keeps your network storage asleep until someone needs it, and wakes it on request.

- Set the hours when the NAS stays awake for quick access; the rest of the day it sleeps and saves power.
- Other apps ask before they wake it: a clear "Wake the NAS?" question, never a wake by accident.
- An AI helper may wake it when a task needs it, at most once an hour.
- See at a glance whether the NAS is awake, how full it is and whether its disks are healthy.
- Synology first; other NAS systems through the same simple adapter.

More in [docs/](docs/).

## Install

You need a machine with Docker and the NAS on the same network.

1. Get the code: `git clone https://github.com/Juloc/nas.git && cd nas`
2. Start it: `docker compose up -d --build`
3. Read the setup code: `docker compose logs app`, open `http://localhost:8080` and create the first account with it.
4. In the settings, area "NAS", enter the NAS's address and MAC address; in "Zugang", the DSM account you made for the app. Then switch "Automatik" on.
