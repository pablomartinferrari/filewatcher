using FileWatcherService;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;

var builder = Host.CreateApplicationBuilder(args);

// Explicitly add JSON configuration
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

// Configure Windows Service
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "File Watcher Service";
});

// Register services
// Choose uploader implementation based on configuration
var uploaderType = builder.Configuration.GetValue<string>("SharePoint:UploaderType") ?? "DirectAPI";
if (uploaderType.Equals("ETCStorageHelper", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<ISharePointUploader, ETCStorageHelperUploadService>();
    Console.WriteLine("Using ETCStorageHelper uploader");
}
else
{
    builder.Services.AddSingleton<ISharePointUploader, SharePointUploadService>();
    Console.WriteLine("Using Direct API uploader");
}

builder.Services.AddHostedService<FileWatcher>();

var host = builder.Build();
host.Run();
