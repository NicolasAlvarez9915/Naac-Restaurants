using Microsoft.EntityFrameworkCore;
using Naac.Persistence;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Naac");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddDbContext<NaacDbContext>(options => options.UseSqlServer(connectionString));
}

builder.Services.AddHealthChecks();

var app = builder.Build();

app.MapHealthChecks("/healthz");

app.Run();

