using BaytReel.Assistant;
using BaytReel.Core;
using BaytReel.Core.Sources;
using BaytReel.Fix;
using BaytReel.Studio;
using BaytReel.Worker.Rendering;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddBaytReelCore(builder.Configuration);
builder.Services.AddBaytReelWorker();
builder.Services.AddFix();
builder.Services.AddStudio();
builder.Services.AddAssistant();

// Website syncs open pages that need JavaScript in a headless browser; the API has none.
builder.Services.AddOptions<RenderOptions>().BindConfiguration(RenderOptions.SectionName);
builder.Services.AddSingleton<SafeFetcher>();
builder.Services.AddSingleton<IPageRenderer, BrowserPageRenderer>();

var host = builder.Build();
host.Run();
