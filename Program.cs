
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Text.Json; // Required for JSON serialization
using System.Linq; // Required for LINQ operations
using System.Collections.Generic; // Required for List<T>

// Create and configure the web application
var builder = WebApplication.CreateBuilder(args);

// Add authentication and authorization services
builder.Services.AddAuthentication();
builder.Services.AddAuthorization();

// Configure Kestrel to listen on localhost:5821
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenLocalhost(5821);
});

var app = builder.Build();

// Add authentication and authorization middleware
app.UseAuthentication();
app.UseAuthorization();

// Add custom middleware to log requests and responses
app.UseMiddleware<RequestResponseLoggingMiddleware>();

// Use centralized exception handling
app.UseExceptionHandler("/error");

// Load or initialize user data
var filePath = "users.json";
var users = new List<User>();

if (File.Exists(filePath))
{
    // Load users from file if it exists
    users = JsonSerializer.Deserialize<List<User>>(File.ReadAllText(filePath));
}
else
{
    // Seed with default users if file doesn't exist
    users.Add(new User { UserName = "Pepito", Id = 1 });
    users.Add(new User { UserName = "Pepe", Id = 2 });
}

// Helper method to validate input
static bool isValidInput(string input)
{
    return string.IsNullOrEmpty(input) ||
        (input.All(char.IsLetterOrDigit) && !input.Contains("<script>"));
}

// Save users to file
void SaveUsers() => File.WriteAllText(filePath, JsonSerializer.Serialize(users));
SaveUsers();

// Middleware to catch unhandled exceptions and return JSON error
app.Use(async (context, next) =>
{
    try
    {
        await next.Invoke();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Unhandled exception: {ex.Message}");

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";

        var errorResponse = new { error = "Internal server error." };
        var json = JsonSerializer.Serialize(errorResponse);

        await context.Response.WriteAsync(json);
    }
});

// Middleware to simulate HTTPS enforcement via query parameter
app.Use(async (context, next) =>
{
    if (context.Request.Query["secure"] != "true")
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("Simulated HTTPS Required");
        return;
    }
    await next();
});

// Middleware to validate input from query string
app.Use(async (context, next) =>
{
    var input = context.Request.Query["input"];
    if (!isValidInput(input))
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("Invalid Input");
        return;
    }
    await next();
});

// Middleware to simulate unauthorized access
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/unauthorized")
    {
        context.Response.StatusCode = 401;
        await context.Response.WriteAsync("Unauthorized Access");
        return;
    }
    await next();
});

// Middleware to simulate authentication and set secure cookie
app.Use(async (context, next) =>
{
    var isAuthenticated = context.Request.Query["authenticated"] == "true";
    if (!isAuthenticated)
    {
        context.Response.StatusCode = 403;
        await context.Response.WriteAsync("Acced Denied");
        return;
    }

    context.Response.Cookies.Append("SecureCookie", "SecureData", new CookieOptions
    {
        HttpOnly = true,
        Secure = true
    });

    await next();
});

// Middleware to simulate async processing
app.Use(async (context, next) =>
{
    await Task.Delay(100); // Simulate delay
    await context.Response.WriteAsync("Processed Asynchronously\n");
    await next();
});

// Root endpoint
app.MapGet("/", () => "I am Root!");

// Error handler endpoint
app.Map("/error", (HttpContext context) =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    return Results.Problem(
        title: "An unexpected error occurred",
        detail: exception?.Message,
        statusCode: 500
    );
});

// GET all users
app.MapGet("/users", () => Results.Ok(users));

// GET user by ID
app.MapGet("/users/{id}", (int id) =>
{
    var user = users.FirstOrDefault(u => u.Id == id);
    return user is null ? Results.NotFound() : Results.Ok(user);
});

// POST create new user
app.MapPost("/users", (User newUser) =>
{
    if (string.IsNullOrWhiteSpace(newUser.UserName))
        return Results.BadRequest("UserName is required.");

    var user = users.FirstOrDefault(u => u.Id == newUser.Id);
    if (user == null)
    {
        users.Add(newUser);
        SaveUsers();
        return Results.Created($"/users/{newUser.Id}", newUser);
    }
    else
    {
        return Results.Conflict("User with this Id already exist.");
    }
});

// PUT update existing user
app.MapPut("/users/{id}", (int id, User newUser) =>
{
    if (string.IsNullOrWhiteSpace(newUser.UserName))
        return Results.BadRequest("UserName is required.");

    var user = users.FirstOrDefault(u => u.Id == id);
    if (user != null)
    {
        user.UserName = newUser.UserName;
        SaveUsers();
        return Results.Ok(user);
    }
    else
    {
        return Results.NotFound();
    }
});

// DELETE user by ID
app.MapDelete("/users/{id}", (int id) =>
{
    var user = users.FirstOrDefault(u => u.Id == id);
    if (user != null)
    {
        users.Remove(user);
        SaveUsers();
        return Results.NoContent();
    }
    else
    {
        return Results.NotFound();
    }
});

// Start the application
app.Run();

// User model
public class User
{
    required public string UserName { get; set; }
    public int Id { get; set; }
}

// Middleware to log request and response data
public class RequestResponseLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestResponseLoggingMiddleware> _logger;

    public RequestResponseLoggingMiddleware(RequestDelegate next, ILogger<RequestResponseLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task Invoke(HttpContext context)
    {
        // Log request details
        context.Request.EnableBuffering();
        var requestBody = await ReadStreamAsync(context.Request.Body);
        _logger.LogInformation($"HTTP Request: {context.Request.Method} {context.Request.Path} \nHeaders: {context.Request.Headers} \nBody: {requestBody}");
        context.Request.Body.Position = 0;

        // Capture response body
        var originalBodyStream = context.Response.Body;
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await _next(context); // Call next middleware

        // Log response details
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var responseText = await new StreamReader(context.Response.Body).ReadToEndAsync();
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        _logger.LogInformation($"HTTP Response: {context.Response.StatusCode} \nHeaders: {context.Response.Headers} \nBody: {responseText}");

        // Copy response back to original stream
        if (context.Response.StatusCode != StatusCodes.Status204NoContent)
        {
            await responseBody.CopyToAsync(originalBodyStream);
        }
    }

    // Helper to read stream content
    private async Task<string> ReadStreamAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync();
    }
}


