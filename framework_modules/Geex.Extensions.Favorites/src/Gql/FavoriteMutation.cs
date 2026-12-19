using Geex.Extensions.Favorites.Core;
using Geex.Gql.Types;

namespace Geex.Extensions.Favorites.Gql;

public sealed class FavoriteMutation(IUnitOfWork work) : MutationExtension<FavoriteMutation>
{
    public Task<FavoriteStatus> AddFavorite(FavoriteReference request, CancellationToken token) => Favorite.Add(work, request, token);
    public Task<bool> RemoveFavorite(FavoriteReference request, CancellationToken token) => Favorite.Remove(work, request, token);
}
