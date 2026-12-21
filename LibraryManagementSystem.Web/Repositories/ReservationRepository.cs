using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class ReservationRepository : IReservationRepository
{
    private readonly IMongoCollection<Reservation> _reservations;

    public ReservationRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _reservations = context.GetCollection<Reservation>(MongoCollectionNames.Reservations);
    }

    public async Task<Reservation?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _reservations.Find(r => r.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reservation>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _reservations.Find(r => r.UserId == userId)
            .SortByDescending(r => r.CreatedAtUtc)
            .ThenByDescending(r => r.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reservation>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return await _reservations.Find(r => r.BookId == bookId)
            .SortBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reservation>> GetActiveByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.BookId, bookId),
            Builders<Reservation>.Filter.In(r => r.Status, [ReservationStatus.Waiting, ReservationStatus.Ready]));

        return await _reservations.Find(filter)
            .SortBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reservation>> GetAllActiveAsync(CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.In(
            r => r.Status,
            [ReservationStatus.Waiting, ReservationStatus.Ready]);

        return await _reservations.Find(filter)
            .SortBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reservation>> GetExpiredReadyAsync(DateTime asOfUtc, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Ready),
            Builders<Reservation>.Filter.Ne(r => r.ExpiresAtUtc, null),
            Builders<Reservation>.Filter.Lte(r => r.ExpiresAtUtc, asOfUtc));

        return await _reservations.Find(filter)
            .SortBy(r => r.ExpiresAtUtc)
            .ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<Reservation?> GetActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.UserId, userId),
            Builders<Reservation>.Filter.Eq(r => r.BookId, bookId),
            Builders<Reservation>.Filter.In(r => r.Status, [ReservationStatus.Waiting, ReservationStatus.Ready]));

        return await _reservations.Find(filter).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> HasActiveForBookAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.BookId, bookId),
            Builders<Reservation>.Filter.In(r => r.Status, [ReservationStatus.Waiting, ReservationStatus.Ready]));

        return await _reservations.Find(filter).AnyAsync(cancellationToken);
    }

    public async Task<bool> HasActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.UserId, userId),
            Builders<Reservation>.Filter.Eq(r => r.BookId, bookId),
            Builders<Reservation>.Filter.In(r => r.Status, [ReservationStatus.Waiting, ReservationStatus.Ready]));

        return await _reservations.Find(filter).AnyAsync(cancellationToken);
    }

    public async Task<long> CountActiveByUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.UserId, userId),
            Builders<Reservation>.Filter.In(r => r.Status, [ReservationStatus.Waiting, ReservationStatus.Ready]));

        return await _reservations.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
    }

    public async Task<long> CountWaitingByBookAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.BookId, bookId),
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Waiting));

        return await _reservations.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
    }

    public async Task<Reservation> CreateAsync(Reservation reservation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        await _reservations.InsertOneAsync(reservation, cancellationToken: cancellationToken);
        return reservation;
    }

    public async Task<Reservation?> TryPromoteOldestWaitingToReadyAsync(
        string bookId,
        DateTime readyAtUtc,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.BookId, bookId),
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Waiting));

        var update = Builders<Reservation>.Update
            .Set(r => r.Status, ReservationStatus.Ready)
            .Set(r => r.ReadyAtUtc, readyAtUtc)
            .Set(r => r.ExpiresAtUtc, expiresAtUtc);

        var options = new FindOneAndUpdateOptions<Reservation>
        {
            Sort = Builders<Reservation>.Sort.Ascending(r => r.CreatedAtUtc).Ascending(r => r.Id),
            ReturnDocument = ReturnDocument.After
        };

        return await _reservations.FindOneAndUpdateAsync(filter, update, options, cancellationToken);
    }

    public async Task<bool> TryFulfillReadyAsync(
        string reservationId,
        string studentUserId,
        DateTime fulfilledAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(reservationId, out _))
        {
            return false;
        }

        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.Id, reservationId),
            Builders<Reservation>.Filter.Eq(r => r.UserId, studentUserId),
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Ready),
            Builders<Reservation>.Filter.Or(
                Builders<Reservation>.Filter.Eq(r => r.ExpiresAtUtc, null),
                Builders<Reservation>.Filter.Gt(r => r.ExpiresAtUtc, fulfilledAtUtc)));

        var update = Builders<Reservation>.Update
            .Set(r => r.Status, ReservationStatus.Fulfilled)
            .Set(r => r.FulfilledAtUtc, fulfilledAtUtc);

        var result = await _reservations.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> SetFulfilledBorrowRequestIdAsync(
        string reservationId,
        string borrowRequestId,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(reservationId, out _))
        {
            return false;
        }

        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.Id, reservationId),
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Fulfilled));

        var update = Builders<Reservation>.Update
            .Set(r => r.FulfilledBorrowRequestId, borrowRequestId);

        var result = await _reservations.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryRevertFulfilledToReadyAsync(
        string reservationId,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(reservationId, out _))
        {
            return false;
        }

        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.Id, reservationId),
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Fulfilled),
            Builders<Reservation>.Filter.Eq(r => r.FulfilledBorrowRequestId, null));

        var update = Builders<Reservation>.Update
            .Set(r => r.Status, ReservationStatus.Ready)
            .Set(r => r.FulfilledAtUtc, null);

        var result = await _reservations.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<Reservation?> TryCancelActiveAndReturnPreviousAsync(
        string reservationId,
        string studentUserId,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(reservationId, out _))
        {
            return null;
        }

        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.Id, reservationId),
            Builders<Reservation>.Filter.Eq(r => r.UserId, studentUserId),
            Builders<Reservation>.Filter.In(r => r.Status, [ReservationStatus.Waiting, ReservationStatus.Ready]));

        var update = Builders<Reservation>.Update
            .Set(r => r.Status, ReservationStatus.Cancelled)
            .Set(r => r.CancelledAtUtc, cancelledAtUtc);

        var options = new FindOneAndUpdateOptions<Reservation>
        {
            ReturnDocument = ReturnDocument.Before
        };

        return await _reservations.FindOneAndUpdateAsync(filter, update, options, cancellationToken);
    }

    public async Task<bool> TryExpireReadyAsync(
        string reservationId,
        DateTime expiredAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(reservationId, out _))
        {
            return false;
        }

        var filter = Builders<Reservation>.Filter.And(
            Builders<Reservation>.Filter.Eq(r => r.Id, reservationId),
            Builders<Reservation>.Filter.Eq(r => r.Status, ReservationStatus.Ready),
            Builders<Reservation>.Filter.Ne(r => r.ExpiresAtUtc, null),
            Builders<Reservation>.Filter.Lte(r => r.ExpiresAtUtc, expiredAtUtc));

        var update = Builders<Reservation>.Update
            .Set(r => r.Status, ReservationStatus.Expired)
            .Set(r => r.ExpiredAtUtc, expiredAtUtc);

        var result = await _reservations.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return false;
        }

        var result = await _reservations.DeleteOneAsync(r => r.Id == id, cancellationToken);
        return result.DeletedCount > 0;
    }
}
