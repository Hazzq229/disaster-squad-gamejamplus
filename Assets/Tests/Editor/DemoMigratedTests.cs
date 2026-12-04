// Reuse the same behavioral checks in the migration destination without
// weakening thresholds or replacing the original IJUN coverage.
public class DemoObstacleTests : LowObstacleTraversalTests
{
    protected override string Scene => "Assets/Scenes/Gameloop_Demo.unity";
}
public class DemoPushTests : ScenePropPushTests
{
    protected override string Scene => "Assets/Scenes/Gameloop_Demo.unity";
}
public class DemoRunningTests : ImportedRunningTests
{
    protected override string Scene => "Assets/Scenes/Gameloop_Demo.unity";
}
public class DemoSurvivorTests : SurvivorFlowTests
{
    protected override string Scene => "Assets/Scenes/Gameloop_Demo.unity";
}
