using Shopper.Desktop.Features;
using Shopper.Desktop.Installation;
using Shopper.Desktop.Registers;

if (args is ["install" or "rollback" or "manifest", ..])
    return Installer.Run(args);

var geist = Path.Combine(AppContext.BaseDirectory, "Fonts", "Geist.ttf");
return DesktopHost.Run(
    new TillApp(RegisterHome.DefaultFolder, OlderTill.DefaultFolder),
    new WindowOptions
    {
        Title = "Shopper",
        Width = 1366,
        Height = 768,
        MinWidth = 1024,
        MinHeight = 700,
    },
    // Geist is one variable file: these are its regular and its semibold.
    new DesktopOptions
    {
        Fonts = new UiFontFiles
        {
            Regular = geist,
            Bold = geist,
            Weight = 430,
            BoldWeight = 600,
        },
    }
);
