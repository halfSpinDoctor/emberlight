using Emberlight.Mac.Tests;

// Test groups land here as Mac-only pure logic (key maps, file-name rules, ImageIO type filtering...) is written.
MacSettingsTests.Run();
BeatTests.Run();
UpscaleTests.Run();

return T.Summary();
