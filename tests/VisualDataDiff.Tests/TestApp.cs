using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;

[assembly: AvaloniaTestApplication(typeof(VisualDataDiff.Tests.TestApp))]

namespace VisualDataDiff.Tests;

public sealed class TestApp : Application
{
	public override void Initialize() => Styles.Add(new FluentTheme());

	// Real Skia rendering (not headless drawing) so text measurement and Render() run for real.
	public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
		.UseSkia()
		.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
