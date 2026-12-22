using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class BorrowRequestRepository : IBorrowRequestRepository
{
    private readonly IMongoCollection<BorrowRequest> _requests;

    public BorrowRequestRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _requests = context.GetCollection<BorrowRequest>(MongoCollectionNames.BorrowRequests);
    }

    public async Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _requests.Find(r => r.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _requests.Find(Builders<BorrowRequest>.Filter.Empty)
            .SortByDescending(r => r.RequestDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _requests.Find(r => r.UserId == userId)
            .SortByDescending(r => r.RequestDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return await _requests.Find(r => r.BookId == bookId)
            .SortByDescending(r => r.RequestDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default)
    {
        return await _requests.Find(r => r.Status == status)
            .SortByDescending(r => r.RequestDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default)
    {
        var cutoff = asOfUtc ?? DateTime.UtcNow;

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Ne(r => r.DueDateUtc, null),
            Builders<BorrowRequest>.Filter.Lt(r => r.DueDateUtc, cutoff));

        return await _requests.Find(filter)
            .SortBy(r => r.DueDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Ne(r => r.DueDateUtc, null),
            Builders<BorrowRequest>.Filter.Lt(r => r.DueDateUtc, asOfUtc),
            Builders<BorrowRequest>.Filter.Eq(r => r.OverdueNotifiedAtUtc, null));

        return await _requests.Find(filter)
            .SortBy(r => r.DueDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(
        DateTime nowUtc,
        DateTime dueBeforeUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Ne(r => r.DueDateUtc, null),
            Builders<BorrowRequest>.Filter.Gt(r => r.DueDateUtc, nowUtc),
            Builders<BorrowRequest>.Filter.Lte(r => r.DueDateUtc, dueBeforeUtc),
            Builders<BorrowRequest>.Filter.Eq(r => r.DueSoonNotifiedAtUtc, null));

        return await _requests.Find(filter)
            .SortBy(r => r.DueDateUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default)
    {
        return await _requests.Find(r => r.BookId == bookId
                && (r.Status == BorrowRequestStatus.Approved || r.Status == BorrowRequestStatus.ReturnRequested))
            .AnyAsync(cancellationToken);
    }

    public async Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, userId),
            Builders<BorrowRequest>.Filter.In(r => r.Status,
            [
                BorrowRequestStatus.Pending,
                BorrowRequestStatus.Approved,
                BorrowRequestStatus.ReturnRequested
            ]));

        return await _requests.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
    }

    public async Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, userId),
            Builders<BorrowRequest>.Filter.Eq(r => r.BookId, bookId),
            Builders<BorrowRequest>.Filter.In(r => r.Status,
            [
                BorrowRequestStatus.Pending,
                BorrowRequestStatus.Approved,
                BorrowRequestStatus.ReturnRequested
            ]));

        return await _requests.Find(filter).AnyAsync(cancellationToken);
    }

    public async Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, userId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Ne(r => r.DueDateUtc, null),
            Builders<BorrowRequest>.Filter.Lt(r => r.DueDateUtc, asOfUtc));

        return await _requests.Find(filter).AnyAsync(cancellationToken);
    }

    public async Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _requests.InsertOneAsync(request, cancellationToken: cancellationToken);
        return request;
    }

    public async Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await _requests.ReplaceOneAsync(r => r.Id == request.Id, request, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryApprovePendingAsync(
        string requestId,
        string reviewerUserId,
        DateTime borrowDateUtc,
        DateTime dueDateUtc,
        DateTime reviewedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Pending));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Approved)
            .Set(r => r.BorrowDateUtc, borrowDateUtc)
            .Set(r => r.DueDateUtc, dueDateUtc)
            .Set(r => r.ReviewedByUserId, reviewerUserId)
            .Set(r => r.ReviewedAtUtc, reviewedAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryRejectPendingAsync(
        string requestId,
        string reviewerUserId,
        string reason,
        DateTime reviewedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Pending));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Rejected)
            .Set(r => r.RejectionReason, reason)
            .Set(r => r.ReviewedByUserId, reviewerUserId)
            .Set(r => r.ReviewedAtUtc, reviewedAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryCancelPendingAsync(
        string requestId,
        string studentUserId,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, studentUserId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Pending));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Cancelled)
            .Set(r => r.CancelledAtUtc, cancelledAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryReturnApprovedAsync(
        string requestId,
        string librarianUserId,
        DateTime returnDateUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Returned)
            .Set(r => r.ReturnDateUtc, returnDateUtc)
            .Set(r => r.ReturnedByUserId, librarianUserId);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryRequestReturnAsync(
        string requestId,
        string studentUserId,
        DateTime returnRequestedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, studentUserId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.ReturnRequested)
            .Set(r => r.ReturnRequestedAtUtc, returnRequestedAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryCancelReturnRequestAsync(
        string requestId,
        string studentUserId,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, studentUserId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.ReturnRequested));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Approved)
            .Set(r => r.ReturnRequestedAtUtc, (DateTime?)null)
            .Set(r => r.ReturnCancelledAtUtc, cancelledAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryReturnDigitalAsync(
        string requestId,
        string studentUserId,
        DateTime returnDateUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.UserId, studentUserId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Returned)
            .Set(r => r.ReturnRequestedAtUtc, returnDateUtc)
            .Set(r => r.ReturnDateUtc, returnDateUtc)
            .Set(r => r.ReturnedByUserId, studentUserId);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryConfirmReturnRequestedAsync(
        string requestId,
        string librarianUserId,
        DateTime confirmedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.ReturnRequested));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.Status, BorrowRequestStatus.Returned)
            .Set(r => r.ReturnDateUtc, confirmedAtUtc)
            .Set(r => r.ReturnedByUserId, librarianUserId);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryMarkOverdueNotifiedAsync(
        string requestId,
        DateTime notifiedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Eq(r => r.OverdueNotifiedAtUtc, null));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.OverdueNotifiedAtUtc, notifiedAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryMarkDueSoonNotifiedAsync(
        string requestId,
        DateTime notifiedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Eq(r => r.DueSoonNotifiedAtUtc, null));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.DueSoonNotifiedAtUtc, notifiedAtUtc);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TrySetDueDateForDevelopmentAsync(
        string requestId,
        DateTime dueDateUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.DueDateUtc, dueDateUtc)
            .Set(r => r.OverdueNotifiedAtUtc, null);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryExtendDueDateAsync(
        string requestId,
        DateTime expectedDueDateUtc,
        DateTime newDueDateUtc,
        string reason,
        string librarianUserId,
        DateTime extendedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(requestId, out _))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, requestId),
            Builders<BorrowRequest>.Filter.Eq(r => r.Status, BorrowRequestStatus.Approved),
            Builders<BorrowRequest>.Filter.Eq(r => r.DueDateUtc, expectedDueDateUtc),
            Builders<BorrowRequest>.Filter.Eq(r => r.ExtensionCount, 0));

        var update = Builders<BorrowRequest>.Update
            .Set(r => r.DueDateUtc, newDueDateUtc)
            .Set(r => r.ExtensionCount, 1)
            .Set(r => r.ExtensionReason, reason)
            .Set(r => r.ExtendedByUserId, librarianUserId)
            .Set(r => r.ExtendedAtUtc, extendedAtUtc)
            .Set(r => r.DueSoonNotifiedAtUtc, null);

        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryRecordResourceFirstOpenAsync(
        string borrowRequestId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(borrowRequestId, out _) || string.IsNullOrWhiteSpace(resourceId))
        {
            return false;
        }

        var filter = Builders<BorrowRequest>.Filter.And(
            Builders<BorrowRequest>.Filter.Eq(r => r.Id, borrowRequestId),
            Builders<BorrowRequest>.Filter.Not(
                Builders<BorrowRequest>.Filter.AnyEq(r => r.OpenedDigitalResourceIds, resourceId)));

        var update = Builders<BorrowRequest>.Update.AddToSet(r => r.OpenedDigitalResourceIds, resourceId);
        var result = await _requests.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await _requests.DeleteOneAsync(r => r.Id == id, cancellationToken);
        return result.DeletedCount > 0;
    }
}
