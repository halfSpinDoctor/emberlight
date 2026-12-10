using Emberlight.Mac.Tests;

// Test groups land here as Mac-only pure logic (key maps, file-name rules, ImageIO type filtering...) is written.
MacSettingsTests.Run();
UpscaleTests.Run();
ModelDownloadTests.Run();

return T.Summary();
