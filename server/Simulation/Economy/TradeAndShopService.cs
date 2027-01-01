using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Ecs;

namespace SandboxMmo.Server.Simulation.Economy;

public sealed class ShopListing
{
    public ulong MerchantEntityId { get; init; }
    public string BuyItem { get; set; } = "gold";
    public int BuyQty { get; set; } = 2;
    public string SellItem { get; set; } = "wood";
    public int SellQty { get; set; } = 2;
    public bool Enabled { get; set; } = true;
}

public sealed class TradeAndShopService
{
    private readonly GameDataCatalog _catalog;
    private readonly Dictionary<ulong, ShopListing> _shops = new();

    public TradeAndShopService(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    public IReadOnlyCollection<ShopListing> Listings => _shops.Values;

    public void Clear() => _shops.Clear();

    public void RestoreShops(IEnumerable<ShopListing> listings)
    {
        _shops.Clear();
        foreach (var s in listings)
        {
            if (s.Enabled && s.MerchantEntityId != 0)
            {
                _shops[s.MerchantEntityId] = s;
            }
        }
    }

    public void RemoveShop(ulong merchantId) => _shops.Remove(merchantId);

    public bool TryGetShop(ulong merchantId, out ShopListing? listing) =>
        _shops.TryGetValue(merchantId, out listing);

    public bool IsValidItem(string? item) =>
        !string.IsNullOrWhiteSpace(item) && _catalog.Items.ContainsKey(item.Trim());

    public bool SetShopListing(ulong merchantId, string buyItem, int buyQty, string sellItem, int sellQty)
    {
        if (!IsValidItem(buyItem) || !IsValidItem(sellItem)) return false;
        int bq = Math.Clamp(buyQty, 1, 99);
        int sq = Math.Clamp(sellQty, 1, 99);
        _shops[merchantId] = new ShopListing
        {
            MerchantEntityId = merchantId,
            BuyItem = buyItem.Trim().ToLowerInvariant(),
            BuyQty = bq,
            SellItem = sellItem.Trim().ToLowerInvariant(),
            SellQty = sq,
            Enabled = true
        };
        return true;
    }

    public List<ShopDto> GetAllShops(IReadOnlyDictionary<ulong, Entity> entities)
    {
        var list = new List<ShopDto>();
        foreach (var shop in _shops.Values)
        {
            if (!shop.Enabled) continue;
            if (!entities.TryGetValue(shop.MerchantEntityId, out var merchant) || merchant.Stats.Hp <= 0)
            {
                continue;
            }
            list.Add(new ShopDto(
                merchant.Id,
                merchant.Identity.DisplayName,
                merchant.Transform.Floor,
                MathF.Round(merchant.Transform.X, 2),
                MathF.Round(merchant.Transform.Y, 2),
                shop.BuyItem,
                shop.BuyQty,
                shop.SellItem,
                shop.SellQty,
                merchant.Inventory.GetCount(shop.SellItem)));
        }
        return list;
    }

    public bool TryExecuteShopPurchase(Entity buyer, Entity merchant, out string resultMsg)
    {
        if (buyer.Id == merchant.Id)
        {
            resultMsg = "Cannot trade with yourself.";
            return false;
        }
        if (buyer.Transform.Floor != merchant.Transform.Floor)
        {
            resultMsg = "Move to the same floor as the merchant to trade.";
            return false;
        }
        float dx = buyer.Transform.X - merchant.Transform.X;
        float dy = buyer.Transform.Y - merchant.Transform.Y;
        if (dx * dx + dy * dy > 5.5f * 5.5f)
        {
            resultMsg = "Move closer to the merchant (within 5.5 tiles).";
            return false;
        }
        if (!_shops.TryGetValue(merchant.Id, out var shop) || !shop.Enabled)
        {
            resultMsg = $"{merchant.Identity.DisplayName} is not running a shop.";
            return false;
        }
        if (buyer.Inventory.GetCount(shop.BuyItem) < shop.BuyQty)
        {
            resultMsg = $"Need {shop.BuyQty} {shop.BuyItem} (have {buyer.Inventory.GetCount(shop.BuyItem)}).";
            return false;
        }
        if (merchant.Inventory.GetCount(shop.SellItem) < shop.SellQty)
        {
            resultMsg = $"{merchant.Identity.DisplayName} is out of {shop.SellItem} stock!";
            return false;
        }

        // Atomic swap
        buyer.Inventory.TryConsume(shop.BuyItem, shop.BuyQty);
        merchant.Inventory.Add(shop.BuyItem, shop.BuyQty);
        merchant.Inventory.TryConsume(shop.SellItem, shop.SellQty);
        buyer.Inventory.Add(shop.SellItem, shop.SellQty);

        if (merchant.Follower is not null)
        {
            merchant.Follower.WoodCarried = merchant.Inventory.GetCount("wood");
            merchant.Follower.AddLog($"Sold {shop.SellQty} {shop.SellItem} for {shop.BuyQty} {shop.BuyItem}!");
        }

        resultMsg = $"Traded {shop.BuyQty} {shop.BuyItem} -> {shop.SellQty} {shop.SellItem} with {merchant.Identity.DisplayName}!";
        return true;
    }

    public bool TryOwnerStockTransfer(Entity owner, Entity merchant, string item, int qty, bool deposit, out string resultMsg)
    {
        if (!IsValidItem(item) || qty <= 0)
        {
            resultMsg = "Invalid item or quantity.";
            return false;
        }
        string cleanItem = item.Trim().ToLowerInvariant();
        int cleanQty = Math.Clamp(qty, 1, 999);

        if (deposit)
        {
            int have = owner.Inventory.GetCount(cleanItem);
            int move = Math.Min(have, cleanQty);
            if (move <= 0)
            {
                resultMsg = $"You have no {cleanItem} to deposit.";
                return false;
            }
            owner.Inventory.TryConsume(cleanItem, move);
            merchant.Inventory.Add(cleanItem, move);
            if (merchant.Follower is not null)
            {
                merchant.Follower.WoodCarried = merchant.Inventory.GetCount("wood");
                merchant.Follower.AddLog($"Owner stocked +{move} {cleanItem}");
            }
            resultMsg = $"Deposited {move} {cleanItem} into {merchant.Identity.DisplayName}.";
            return true;
        }
        else
        {
            int have = merchant.Inventory.GetCount(cleanItem);
            int move = Math.Min(have, cleanQty);
            if (move <= 0)
            {
                resultMsg = $"{merchant.Identity.DisplayName} has no {cleanItem} to withdraw.";
                return false;
            }
            merchant.Inventory.TryConsume(cleanItem, move);
            owner.Inventory.Add(cleanItem, move);
            if (merchant.Follower is not null)
            {
                merchant.Follower.WoodCarried = merchant.Inventory.GetCount("wood");
                merchant.Follower.AddLog($"Owner took -{move} {cleanItem}");
            }
            resultMsg = $"Withdrew {move} {cleanItem} from {merchant.Identity.DisplayName}.";
            return true;
        }
    }
}
