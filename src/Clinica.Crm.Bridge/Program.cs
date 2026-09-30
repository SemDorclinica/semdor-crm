using Clinica.Crm.Bridge;
using Clinica.Crm.Contracts;
using Clinica.Infrastructure;
using System.Security.Cryptography;
using System.Text;

var builder=WebApplication.CreateBuilder(args);
// Private service: no public listener and no browser cookies. Deploy alongside the clinic database.
builder.WebHost.UseUrls("http://127.0.0.1:5190");
var key=builder.Configuration["CRM_BRIDGE_KEY"]??"";
if(key.Length<32)throw new InvalidOperationException("Configure CRM_BRIDGE_KEY com ao menos 32 caracteres.");
var connection=builder.Configuration.GetConnectionString("Clinica");
if(string.IsNullOrWhiteSpace(connection))throw new InvalidOperationException("Configure a conexão da clínica. A ponte não cria nem migra bancos.");
builder.Services.AddClinica(connection);
builder.Services.AddScoped<ClinicAgendaBridge>();
builder.Services.AddScoped<ClinicRecallBridge>();
builder.Services.AddScoped<ClinicSchedulingBridge>();
builder.Logging.AddFilter("Microsoft.AspNetCore",LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore",LogLevel.Critical);
var app=builder.Build();
app.Use(async(ctx,next)=>{
    if(ctx.Connection.RemoteIpAddress is not {} ip||!System.Net.IPAddress.IsLoopback(ip)){ctx.Response.StatusCode=403;return;}
    var expected=SHA256.HashData(Encoding.UTF8.GetBytes("Bearer "+key));
    var actual=SHA256.HashData(Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString()));
    if(!CryptographicOperations.FixedTimeEquals(expected,actual)){ctx.Response.StatusCode=401;return;}
    ctx.Response.Headers.CacheControl="no-store";
    try{await next();}
    catch(InvalidOperationException){ctx.Response.StatusCode=409;await ctx.Response.WriteAsJsonAsync(new{error="A agenda mudou ou a operação não é permitida. Confira o horário."});}
    catch(Microsoft.EntityFrameworkCore.DbUpdateException){ctx.Response.StatusCode=409;await ctx.Response.WriteAsJsonAsync(new{error="Conflito na agenda. Atualize antes de continuar."});}
});
app.MapGet("/crm/snapshot",(ClinicAgendaBridge bridge,CancellationToken ct)=>bridge.Snapshot(ct));
app.MapGet("/crm/recall",(ClinicRecallBridge bridge,CancellationToken ct)=>bridge.Snapshot(ct));
app.MapPost("/crm/recall/notice",(RecallNotice input,ClinicRecallBridge bridge,CancellationToken ct)=>bridge.Notice(input,ct));
app.MapPost("/crm/decision",(ClinicDecision input,ClinicAgendaBridge bridge,CancellationToken ct)=>bridge.Decide(input,ct));
app.MapPost("/crm/v1/appointments/slots", (ClinicSlotQuery input, ClinicSchedulingBridge bridge, CancellationToken ct) => bridge.Slots(input, ct));
app.MapPost("/crm/v1/appointments/reschedule", async (ClinicReschedule input, ClinicSchedulingBridge bridge, CancellationToken ct) => {
    if (builder.Configuration["CRM_SCHEDULING_ENABLED"] != "true") return Results.Json(new { error = "Remarcação ainda não habilitada nesta integração." }, statusCode: 409);
    return Results.Ok(await bridge.Reschedule(input, ct));
});
app.Run();
