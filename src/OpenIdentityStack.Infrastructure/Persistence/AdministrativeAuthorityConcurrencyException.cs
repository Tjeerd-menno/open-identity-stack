using Microsoft.EntityFrameworkCore;

namespace OpenIdentityStack.Infrastructure.Persistence;

internal sealed class AdministrativeAuthorityConcurrencyException(string message)
    : DbUpdateConcurrencyException(message), IConcurrencyConflict;
