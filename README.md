# Library Book Borrowing & Management System (Part 1: Project Setup)

A web application built with **C#**, **.NET 10**, **ASP.NET Core MVC**, **MongoDB Atlas**, and an upcoming **Event-Driven** architecture for **Student**, **Librarian**, and **Admin** roles.

## Project Structure

```text
LibraryManagementSystem/
├── LibraryManagementSystem.slnx
├── README.md
├── LibraryManagementSystem.Web/
│   ├── Controllers/          # MVC controllers (HomeController)
│   ├── Data/                 # MongoDbContext and MongoDbHealthCheck
│   ├── Events/               # Domain & integration events (upcoming parts)
│   ├── Models/               # Domain models and ErrorViewModel
│   ├── Repositories/         # MongoDB repositories (upcoming parts)
│   ├── Services/             # Application services (upcoming parts)
│   ├── Settings/             # Strongly-typed configuration classes (MongoDbSettings)
│   ├── ViewModels/           # MVC view models (upcoming parts)
│   ├── Views/                # Razor views & Bootstrap 5 layout
│   ├── wwwroot/              # Static assets (Bootstrap 5, CSS, JS)
│   ├── appsettings.json
│   ├── appsettings.Development.json
│   └── Program.cs
└── LibraryManagementSystem.Tests/
    ├── HomeControllerTests.cs
    ├── MongoDbContextTests.cs
    ├── MongoDbHealthCheckTests.cs
    └── MongoDbSettingsTests.cs
```

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- A [MongoDB Atlas](https://www.mongodb.com/atlas) cluster (the free M0 tier works great)
  - Create a database user with read/write permissions
  - Allow your current IP address in **Network Access**
  - Copy your SRV connection string (`mongodb+srv://...`)

## Setup Instructions

### 1. Restore NuGet packages

```bash
dotnet restore
```

### 2. Configure the MongoDB connection string using .NET User Secrets

Never commit your MongoDB Atlas connection string to `appsettings.json` or Git. Store it locally with .NET User Secrets:

```bash
dotnet user-secrets set "MongoDbSettings:ConnectionString" "<YOUR_MONGODB_ATLAS_CONNECTION_STRING>" --project LibraryManagementSystem.Web
```

You can verify stored secrets with:

```bash
dotnet user-secrets list --project LibraryManagementSystem.Web
```

> **Note:** `DatabaseName` defaults to `"library_db"` in `LibraryManagementSystem.Web/appsettings.json`.

## Running the Application

Start the MVC web app:

```bash
dotnet run --project LibraryManagementSystem.Web
```

Then open the URL printed in the terminal (for example, `https://localhost:7287` or `http://localhost:5081`).

### Available Endpoints

- `/` — Responsive Bootstrap 5 home page introducing the Library Management System
- `/health` — Pings MongoDB (`{ ping: 1 }`) and returns HTTP `200` (`"status": "healthy"`) or HTTP `503` (`"status": "unhealthy"`)
- `/Home/Error` — Friendly error page (also triggered automatically for 404/HTTP status codes)

## Running Tests

Run the xUnit test suite:

```bash
dotnet test
```
