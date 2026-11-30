using BaytReel.Core;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddBaytReelCore(builder.Configuration);
builder.Services.AddBaytReelWorker();

var host = builder.Build();
host.Run();
