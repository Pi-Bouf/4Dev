# Open questions — server port

Points where the C++ 5.0 behaviour is odd, unclear or possibly unintended, kept here until someone who knows the live
game (a long-time player, an old server admin) can say what it should be. Each entry says what the port does today.
When one is settled, move it to **Settled** with the answer and the date.

## Waiting for an answer

### Dungeon monsters never come back until a restart (decided for now: match C++)
- **What:** every spawn of maps **3–17, 2200 and 2201** (about 4,150 points, the monsters are found nowhere else) has a
  respawn delay of 0 in `TMONSPAWNCHART`. In the C++ (`TAICmdLeave.cpp:54`), a corpse whose spawn has no delay chains
  `AT_TIMEOUT` → Remove: the monster is taken out of its spawn for good, until the map server restarts. Nothing else
  refills those spawns (the only spawn resets are the territory wars').
- **Port today (2026-12-26, batch M1):** matches the C++ — those maps empty as they are cleared. Before M1 the .NET
  respawned them right away.
- **Question:** were these dungeons meant to stay cleared until the daily restart, or did the live servers refill them
  some other way (a restart schedule, an event, a later patch)? If they should refill, the options are a respawn time for
  delay-0 spawns, or a dungeon reset.

### Taming without the "tameable" flag
- **What:** C++ 5.0 commented out the `m_bTame` check of the taming skill (`TObjBase.cpp:3850`): any monster at or below
  the caster's level can be tamed. OLD and OLDER (3.3) required the monster chart's tameable flag.
- **Port today:** keeps the old rule, so only monsters with the flag can be tamed (`MapService.Tame.cs:42`, chosen with
  the old self-cast Evocate when taming was ported). This is one of the few places the port follows OLD rather than 5.0.
- **Question:** was this a deliberate 5.0 change, or a debugging leftover? If deliberate, drop the flag check.

## Settled

_(none yet)_
