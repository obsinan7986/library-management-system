namespace LibraryManagementSystem.Web.Data;

/// <summary>
/// Central MongoDB collection names used across repositories and index initializers.
/// </summary>
public static class MongoCollectionNames
{
    public const string Users = "users";
    public const string Books = "books";
    public const string BorrowRequests = "borrow_requests";
    public const string Fines = "fines";
    public const string Notifications = "notifications";
    public const string ActivityLogs = "activity_logs";
    public const string DigitalResources = "digital_resources";
    public const string Reservations = "reservations";
    public const string Categories = "categories";
    public const string Purchases = "purchases";
}
