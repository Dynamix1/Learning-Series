using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;


var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAntiforgery();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();


var app = builder.Build();

if (app.Environment.IsDevelopment() || app.Environment.IsProduction())
{
    app.UseSwagger();
    app.UseSwaggerUI();

    app.MapGet("/", () => Results.Redirect("/swagger/index.html"));
}

app.UseHttpsRedirection();

app.UseAntiforgery();


app.MapPost("/api/statements/upload", async (string accountId, IFormFile file, ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(accountId))
    {
        return Results.BadRequest("Account ID is required.");
    }
    if (file == null || file.Length == 0)
    {
        return Results.BadRequest("File is required.");
    }

    if (!file.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest("Only PDF files are accepted for this prototype.");
    }

    try
    {
        var statement = new Statement { AccountId = accountId };
        var fileName = $"{statement.StatementId}_{file.FileName}";
        var fullPath = Path.Combine(DataStore.StatementDirectory, fileName);

        using (var stream = new FileStream(fullPath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        statement.FilePath = fullPath;
        DataStore.Statements[statement.StatementId] = statement;

        logger.LogInformation("Statement uploaded and saved to: {Path}", fullPath);

        var token = new DownloadToken { StatementId = statement.StatementId };
        DataStore.Tokens[token.TokenId] = token;

        var downloadUrl = $"/api/statements/download/{token.TokenId}";

        return Results.Ok(new
        {
            Message = "Statement uploaded successfully.",
            StatementId = statement.StatementId,
            DownloadToken = token.TokenId,
            ExpiresUtc = token.Expiration,
            DownloadLink = downloadUrl
        });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Error during file upload.");
       
        return Results.Problem(
            detail: "Internal server error during file processing.",
            statusCode: StatusCodes.Status500InternalServerError,
            title: "Upload Failed"
        );
    }

})
.WithName("UploadStatement")
.Accepts<IFormFile>("multipart/form-data")
.DisableAntiforgery()
.WithDescription("Uploads a PDF statement and returns a secure, time-limited token.");


app.MapGet("/api/statements/download/{tokenId}", (string tokenId, ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(tokenId))
    {
        return Results.BadRequest("A download token is required.");
    }

    if (!DataStore.Tokens.TryGetValue(tokenId, out var token) || token.IsRevoked)
    {
        return Results.NotFound("Invalid or revoked download token.");
    }

    if (token.Expiration < DateTime.UtcNow)
    {
        token.IsRevoked = true;
        logger.LogWarning("Attempted use of expired token: {TokenId}", tokenId);

        return Results.Problem(
            detail: "Download link has expired.",
            statusCode: StatusCodes.Status401Unauthorized,
            title: "Unauthorized Access"
        );
    }

    if (!DataStore.Statements.TryGetValue(token.StatementId, out var statement))
    {
        logger.LogError("Statement not found for valid token: {TokenId}, StatementId: {StatementId}", tokenId, token.StatementId);
   
        return Results.Problem(
            detail: "Statement data missing.",
            statusCode: StatusCodes.Status500InternalServerError,
            title: "Data Integrity Error"
        );
    }

    if (!File.Exists(statement.FilePath))
    {
        logger.LogError("Physical file not found: {Path}", statement.FilePath);
        return Results.NotFound("The statement file is currently unavailable.");
    } 

    logger.LogInformation("Serving file for token: {TokenId}, Path: {Path}", tokenId, statement.FilePath);

    var fileStream = File.OpenRead(statement.FilePath);
    var fileName = Path.GetFileName(statement.FilePath);

    return Results.File(fileStream, "application/pdf", fileName);

})
.WithName("DownloadStatement")
.WithDescription("Uses a time-limited token to download the secure PDF statement.");


app.Run();

public partial class Program { }

public class Statement
{
    public string StatementId { get; set; } = Guid.NewGuid().ToString();
    public string AccountId { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class DownloadToken
{
    public string TokenId { get; set; } = Guid.NewGuid().ToString();
    public string StatementId { get; set; } = string.Empty;
    public DateTime Expiration { get; set; } = DateTime.UtcNow.AddMinutes(15);
    public bool IsRevoked { get; set; } = false;
}

public static class DataStore
{
    public static readonly Dictionary<string, Statement> Statements = new(); 
    public static readonly Dictionary<string, DownloadToken> Tokens = new(); 
    public static readonly string StatementDirectory = Path.Combine(AppContext.BaseDirectory, "Statements");

    static DataStore()
    {
        if (!Directory.Exists(StatementDirectory))
        {
            Directory.CreateDirectory(StatementDirectory);
        }
    }
}