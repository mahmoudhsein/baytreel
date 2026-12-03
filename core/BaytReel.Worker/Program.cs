using BaytReel.Core;
using BaytReel.Fix;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddBaytReelCore(builder.Configuration);
builder.Services.AddBaytReelWorker();
builder.Services.AddFix();

var host = builder.Build();
host.Run();
