# Auto Gravity Assist 0.1.15: bug notes and tested fixes

Notes for the author of [Auto Gravity Assist](https://steamcommunity.com/sharedfiles/filedetails/?id=3868641989) and for any coding agent working on it. They come from a player who likes the mod, and were worked out with Claude, an AI assistant.

- The mod's source is not here. These notes name its methods and fields, and describe what they do in our own words.
- [`fixes/AutoGravityAssistFixes.cs`](fixes/AutoGravityAssistFixes.cs) is our own code: a small separate Harmony plugin that repairs the bugs from outside, so each fix could be tried in the game. Inside the mod each fix is only a few lines, shown below. Take, change or ignore any of it. No credit is needed.
- Every fix has its own switch in the plugin's config, so each bug can be seen with the fix off and on.

## Summary

| # | Bug | Where | Fix tested in game |
|---|---|---|---|
| 1 | **Crash:** with the assist on, clicking a place on the chart where no assist helps closes the game | `GAView.Pick`, `GAView.RestoreRows` | official build |
| 2 | Ships that can do constant acceleration never get the assist panel, even when set to Impulse | `GAView.Bind` | both builds |
| 3 | Cancelling an assisted trip before launch leaves the ship unusable until save and load | `ChainVisibility.CancelChainBeforeLaunch` | both builds |
| 4 | Turning the assist off selects an impossible flight that OK accepts | `GAView.RestoreRows` | both builds |
| 5 | Planet list and checkbox show on the Cargo page | `GAView.Bind` | both builds |
| 6 | The window slider shows the wrong number of years after Optimal | `GAView.SetupRange` | both builds |
| 7 | Smaller points, from reading or seen once | several | no |

Bugs 1, 3, 4 and 5 were seen on both the official build and the experimental build of January 2027, bugs 2 and 6 on the experimental one. All of it was in a large late-game save with many other mods installed. With the fixes, an Ariane on Impulse carried 3000 t of cargo from Earth orbit to Mars past Venus on the official build, with a save and load before launch.

## 1. Crash when clicking the chart

**What the player sees.** Gravity assist is on. The player clicks a place on the chart where a direct flight is the best one. The game closes at once, without a message. For Earth orbit to Mars about half of all places with a flight do this.

**Cause.** Endless recursion, which ends in a stack overflow that no `catch` can stop:

1. The chart's click calls `PMTabSchedule.PublicGridClicked(i, j)`, and the `SelectRoute` prefix passes it to `GAView.Pick`.
2. The chosen route has `Assist == false`, so `Pick` calls `RestoreRows`.
3. `RestoreRows` calls `PublicGridClicked(0, 0)`. The assist is still on, so `SelectRoute` passes that to `Pick` again.
4. Cell (0, 0) has no assist either, so it goes back to step 2, forever.

**How it was checked.** On the official build without the reference plugin, by calling `PublicGridClicked` for such a cell. This is the method the chart's own click calls. The game closed. The same happened on the experimental build, also with a mouse press on the chart, with the reference plugin present but its fix 4 switched off.

**Fix.** `Pick` must restore the labels and the slider without clicking again. It returns `false` right after, so the game handles the player's own click anyway. With the reference plugin, a mouse press on the chart (sent to `DeltaVPicker.OnPointerDown`) at such a place now selects the direct flight and the game keeps running:

```csharp
void RestoreRows(bool selectDirect)   // Pick passes false, ChangeMode(false) passes true
```

## 2. Ships with constant acceleration are left out

**What the player sees.** Atlas, Nike, Sirius, Zeus, Ariane and the interstellar ships show no assist controls, although the planner lets the player pick Impulse for them. Late in a game these are nearly all the ships a player has.

**Cause.** `GAView.Bind` hides the controls when `SpacecraftType.ConstanceAcceleration` is true. That property says what the ship type *can* do. What the player *chose* is `PMMissionParameter.Burst`: `true` is Impulse, `false` is Constant acceleration. The game sets it in `PMConstantAcceleration.BursChange` and `ChangeConstanceAcceleration`, and forces it to `true` in `SetBurst` when the route does not allow constant acceleration.

**Fix.** Block only when the choice really is constant acceleration:

```csharp
bool constantAcceleration = pm.SC.GetTypeSpaceCraft().ConstanceAcceleration && !pm.Burst;
```

**Second half of the fix: the controls must come back when the player switches.** Both handlers first switch the `PMPorkchop` object on or off, then call `SetBurst`, and last call `PMTabSchedule.SolarAndConstantAccelerationSCEnableDisableUI()`. So:

- Choosing Constant acceleration disables the chart, and `GAView.OnDisable` hides the controls. That already works.
- Choosing Impulse enables the chart again, but during `GAView.OnEnable` `Burst` still has the old value. Call `Bind(tab)` from a postfix on `SolarAndConstantAccelerationSCEnableDisableUI` when the chart is active and the header is hidden.

Nothing else was needed. `NativeQueue.Make` already copies `Burst` to both legs, so both are planned as impulse flights.

## 3. Cancelling before launch leaves the ship stuck

**What the player sees.** Both legs disappear from the mission list, but the ship never returns to the planner's ship list. Saving and loading frees it. Cancelling an ordinary mission with the same ship works.

**State afterwards.** `Spacecraft.currentPhase` stays `PlanedMission` and `queuedMissions` still has one entry.

**Cause.**

1. `CancelChainBeforeLaunch` calls `Cancel()` on the second mission. `MissionInfo.Cancel()` sets `mission.cancel`, but not `mission.trajectoryObject.cancel`. Only `CancelAllDependsMissionInfo` sets that flag, and it skips missions that are already cancelled.
2. Then it calls `Spacecraft.CancelMission(first)`. While the phase is `PlanedMission` and `queuedMissions` is not empty, that method only runs `DeleteCanceledFromQueuedMissionList()` and returns. It never reaches the part that changes the phase to `None`.
3. `DeleteCanceledFromQueuedMissionList()` removes entries by `trajectoryObject.cancel`. The flag was never set, so the second leg stays queued.

**Fix.** Empty the queue first, then cancel the first leg:

```csharp
if (second.trajectoryObject != null) second.trajectoryObject.cancel = true;
second.Cancel();
AccessTools.Method(typeof(Spacecraft), "DeleteCanceledFromQueuedMissionList").Invoke(ship, null);
ship.CancelMission(first);   // the queue is empty now, so this resets the ship's phase
```

Calling only `ship.CancelMission(first)` is not enough. We tried it on the experimental build: the queue is emptied, but the phase still stays `PlanedMission`. That part is the game's own bug.

**Same risk elsewhere (from reading, not tested).** When the second leg fails in `CommitSelected`, the cleanup calls `MissionInfo.Cancel()` on both missions and never `Spacecraft.CancelMission`. The same helper should be used there.

## 4. Turning the assist off selects an impossible flight

**What the player sees.** After unticking Gravity assist, the plan reads for example Earth to Saturn in 4 months, or Mars in 33 days, with 0 km/s and almost no fuel. OK stays enabled. The mission can be scheduled, and the ship really arrives. The pointer on the chart still marks another place.

**Cause.** `GAView.RestoreRows` refreshes the planner with `tab.PublicGridClicked(0, 0)`. Cell (0, 0) is the chart's bottom-left corner: earliest departure with earliest arrival. There is normally no flight there.

**Fix.** Click a cell that has a flight. The direct costs are already in `available.Direct`:

```csharp
int best = -1;
for (int k = 0; k < direct.Length; k++)
    if (direct[k] > 0 && !double.IsInfinity(direct[k]) && (best < 0 || direct[k] < direct[best])) best = k;
if (best >= 0) { PlacePointer(best / height, best % height); tab.PublicGridClicked(best / height, best % height); }
```

Going back to the cell the player had before the assist would be even nicer.

## 5. Controls on the Cargo page

**What the player sees.** The planet list floats outside the planner's top-left corner and the Gravity assist checkbox lies over the cargo list.

**Cause.** `Bind` always shows the controls. It can run while the chart is not on screen, because the game can calculate the chart before the Flight plan page opens. `OnDisable` has already run by then, so nothing hides them again.

**Fix.** At the end of `Bind`, keep `header`, `selector` and `rangeRoot` hidden unless `gameObject.activeInHierarchy`, and call `Bind(tab)` again from `OnEnable`.

## 6. The slider shows the wrong number of years

**What the player sees.** Widen the window to 8 years with the assist off, then press Optimal. The game resets the chart to its normal width, which is its usual behavior. The slider still says 8 years, and setting 8 again does nothing.

**Cause.** `SetupRange` only reads the chart's dates when the route or ship changes, so `currentYears` keeps the old value, and `OnTimeRange` ignores a value equal to `currentYears`.

**Fix.** After a chart update that the slider did not cause (`rangeInFlight` is false), set `currentYears`, the slider and its text from the picker's `_dateDepartureStart` and `_dateDepartureEnd`.

## 7. Smaller points

- `HideDateArrows` hides the game's two date arrows beside the chart even while the assist is off. Hiding them only while `Active` would give them back to players who use them.
- "20T min vs 28T direct" compares the same two dates only. The game's own Optimal found 16 t for that route. A third number, the cheapest direct flight on the chart, would make the comparison fair.
- A plan leaving on the very first day was refused once with "Native ship availability misses selected encounter." and worked on the second try. Probably the chart had become a day old.
- `MissionCargoUIFix` only works if the SHA-256 of `Assembly-CSharp.dll` matches one fixed value, so it switches itself off on every other build, including the experimental one. Checking that the needed fields and methods exist would survive game updates.
- The second leg's mission has the name "empty".

## What worked well

Flights with cargo, saving and loading before launch and in flight, the fuel for both legs, and a year of play with about 75 other mods, all without new errors. On the experimental build a trip also finished after the mod was removed in mid-flight. The mod and [Far Transfer Window](https://github.com/grimacester/solar-expanse-mods) work together: for Pluto to Earth the two find a far cheaper route than the slider alone.

## Trying the fixes

```powershell
.\fixes\build.ps1 -Game "C:\path\to\Solar Expanse" -Csc "C:\path\to\csc.exe"
```

Put `AutoGravityAssistFixes.dll` in `BepInEx\plugins` beside the mod. It is meant for comparing, not for players: once the mod has its own fixes, this plugin is not needed.
