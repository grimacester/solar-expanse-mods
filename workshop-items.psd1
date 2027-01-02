# What each Steam Workshop item contains. package.ps1 builds the item folders from this.
# A base-game fix ships in Bug Fixes and in every feature mod that touches the same part of the game.
# That is safe: BepInEx loads one copy per plugin GUID, the one with the highest version, and skips the rest, so
#   - never change a fix's GUID, and
#   - raise its version on every change (package.ps1 checks this against earlier releases).
@{
  SolarExpanseBugFixes      = 'RouteSaveFix', 'StationIdFix', 'StationRemovalRedirect', 'StationSolarFix', 'TransmitterFix', 'CyclicFailReason',
                              'CyclicFastestFix', 'FleetLaunchFix', 'DeltaVGuard', 'AsteroidMassFix', 'CapturedDistanceFix', 'ElevatorLoadFix',
                              'ContractStationRetarget', 'YearTickFix', 'DropRingFix', 'LoadClimateFix', 'RouteEditFix', 'DepletionTimeFix',
                              'SlowExitFix', 'FlightMemoryFix', 'LoadTimeFix', 'CapturedFreightFix', 'AirlessLauncherFix', 'TooltipFlipFix',
                              'TinyLeftoversFix', 'ShipPaintLoadFix', 'RocketWaitFix', 'RivalThinkingFix', 'LaunchPadFix'
  SolarExpanseCompatPatches = 'DepositSelectorFix', 'TedditOrbitFix', 'StationReceiverFix', 'OrbitCyclerFix', 'LagFix', 'UXTweaksTrim', 'TransmitterFix'

  BalancedTransfer  = 'BalancedTransfer', 'CyclicFastestFix', 'CyclicFailReason', 'DeltaVGuard'      # cyclic legs, planner delta-v
  MassDriverCap     = 'MassDriverCap', 'RouteSaveFix', 'RouteEditFix', 'CyclicFastestFix', 'CyclicFailReason', 'AirlessLauncherFix', 'LaunchPadFix'        # mass-driver routes, wait for cargo
  CatapultCadence   = 'CatapultCadence', 'RouteSaveFix', 'RouteEditFix', 'CyclicFastestFix', 'CyclicFailReason', 'AirlessLauncherFix'      # catapult routes
  MissionNames      = 'MissionNames', 'RouteSaveFix', 'RouteEditFix'                                                 # the save gave catapult routes one shared name
  PlannerAutoSelect = 'PlannerAutoSelect', 'FleetLaunchFix', 'DeltaVGuard'                           # the planner's ship list and delta-v
  FarTransferWindow = 'FarTransferWindow', 'DeltaVGuard'                                             # planner delta-v
  ElevationMaps     = 'ElevationMaps'                                                                # DLL plus its maps folder
  OuterBelts        = 'OuterBelts', 'AsteroidMassFix', 'CapturedDistanceFix', 'FleetLaunchFix'       # whole-asteroid pushes, captured bodies
  CapturedMoons     = 'CapturedMoons', 'AsteroidMassFix', 'CapturedDistanceFix', 'ElevatorLoadFix', 'FleetLaunchFix', 'DeltaVGuard', 'CapturedFreightFix'
  ImpactMaterials   = 'ImpactMaterials', 'AsteroidMassFix', 'ElevatorLoadFix', 'FleetLaunchFix'      # pushes, counterweights
  MirrorReadout     = 'MirrorReadout', 'CapturedDistanceFix', 'TooltipFlipFix'                                         # distance to the Sun
  RealisticClimate  = 'RealisticClimate', 'CapturedDistanceFix', 'LoadClimateFix', 'AirlessLauncherFix', 'TooltipFlipFix'                  # distance to the Sun
  HabitabilityRework = 'HabitabilityRework', 'YearTickFix', 'DepletionTimeFix', 'TooltipFlipFix'              # yearly growth; plus its Teddit data
  PopulationReadout = 'PopulationReadout', 'YearTickFix', 'TooltipFlipFix'                                             # yearly growth

  EarthGov          = 'EarthGov', 'LaunchFuelFix', 'LaunchPadFix'                                                    # LaunchFuelFix ships only here: players count on fuel from nowhere

  KeepDiscovering = 'KeepDiscovering', 'ElevatorLoadFix'                                               # observatories
  NoQueuePopup    = 'NoQueuePopup'
  ShortageWarning = 'ShortageWarning', 'DepletionTimeFix', 'TooltipFlipFix'                                          # steady time-left numbers
  EnterConfirms   = 'EnterConfirms'
  MoreFavorites   = 'MoreFavorites'
  FacilityOrder   = 'FacilityOrder'
  ColonyInfo      = 'ColonyInfo'
  CameraChanges   = 'CameraChanges'
  MoonFreight     = 'MoonFreight', 'AirlessLauncherFix'                                                    # plus its Teddit data (tech Local Tug Fleets)
  TinyMoonOrbitRemover = 'TinyMoonOrbitRemover'
  SurfaceToOrbitRebalance = 'SurfaceToOrbitRebalance', 'RocketWaitFix', 'LaunchPadFix'
  SimpleResearchChanges = 'SimpleResearchChanges'
}
