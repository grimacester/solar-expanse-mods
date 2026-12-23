# One line per base-game fix, for Workshop descriptions and release notes. package.ps1 needs a line for every plugin in Bug Fixes.
@{
  RouteSaveFix            = 'each mass-driver and catapult route is saved with its own name, count and pause state, not the first one''s.'
  StationIdFix            = 'a new station never gets the ID of a station that still exists.'
  StationRemovalRedirect  = 'scrapping a station no longer loses its routes and the ships flying there.'
  StationSolarFix         = 'loading a save no longer adds another hidden solar panel to every station.'
  TransmitterFix          = 'power transmitter percentages are shares of its capacity, and the body counts only the power really sent.'
  CyclicFailReason        = '"Cyclical mission could not be created" now says which route and leg failed, and why.'
  CyclicFastestFix        = 'later legs of routes set to Fastest really fly fast; routes waiting for cargo load in turn and leave 10 t of each cargo resource at the pickup body; a surface-to-orbit route whose launch building was replaced switches to the launcher that is there, with a notification.'
  FleetLaunchFix          = 'ships that flew in a fleet no longer get stuck at launch, and cyclic route ships are no longer lent out or stranded.'
  DeltaVGuard             = 'a hop within one orbit no longer shows a delta-v of -2.1 billion and a huge fuel cost.'
  AsteroidMassFix         = 'pushing a whole asteroid costs fuel for every ship and for a realistic mass, so MUCH MORE FUEL than in the base game; rocks too big to crash safely (about 60 km) are refused. Want the old cheap pushes back? In BepInEx\config\com.grimacester.solarexpanse.asteroidmassfix.cfg set Enabled = false under [General] (turns the whole fix off) and restart the game. To drop only the size limit, set Enabled = false under [CrashLimit].'
  CapturedDistanceFix     = 'a body captured into a planet''s orbit uses the planet''s distance to the Sun for solar power after a load.'
  ElevatorLoadFix         = 'loading a save no longer sends a space elevator counterweight''s stock to low orbit again.'
  ContractStationRetarget = 'a contract tied to a scrapped or destroyed station moves to another of your stations.'
  YearTickFix             = 'yearly population growth comes every 1 January, even if you reload during the year.'
  MagnetosphereLayerFix   = 'the Magnetospheres map layer shows every body''s magnetic field.'
  LaunchFuelFix           = 'fuel bought for a launch comes out of the fuel for sale on your home body instead of appearing from nowhere.'
}
