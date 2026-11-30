using BaytReel.Core;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddBaytReelCore(builder.Configuration);

var host = builder.Build();
host.Run();
