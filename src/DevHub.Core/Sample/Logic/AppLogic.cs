namespace MyApp;

public sealed class Item
{
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public bool Bought { get; set; }
}

public sealed class AppLogic
{
    private readonly List<Item> _items = Storage.Load<List<Item>>("items");

    public IReadOnlyList<Item> Items => _items;

    public decimal LeftToBuy => _items.Where(i => !i.Bought).Sum(i => i.Price);

    public void Add(string name, decimal price)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Type what you want to buy.");
        if (price < 0) throw new ArgumentException("The price can't be below zero.");
        _items.Add(new Item { Name = name, Price = price });
        Save();
    }

    public void SetBought(Item item, bool bought)
    {
        item.Bought = bought;
        Save();
    }

    public void Remove(Item item)
    {
        _items.Remove(item);
        Save();
    }

    private void Save() => Storage.Save("items", _items);
}
