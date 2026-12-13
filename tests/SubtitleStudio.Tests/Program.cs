using SubtitleStudio.Tests;

var runner = new TestRunner();
CoreTests.Register(runner);
AppAndCliTests.Register(runner);
return await runner.RunAllAsync();
