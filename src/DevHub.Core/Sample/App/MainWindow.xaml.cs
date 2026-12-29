using System.Windows;
using System.Windows.Controls;

namespace MyApp;

public partial class MainWindow : Window
{
    private readonly AppLogic _logic = new();

    public MainWindow()
    {
        InitializeComponent();
        Refresh();
    }

    private void Refresh()
    {
        List.ItemsSource = _logic.Items.ToList();
        Total.Text = $"Left to buy: {_logic.LeftToBuy:N2}";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        Problem.Text = "";
        if (!Numbers.TryRead(Price.Text, out decimal price))
        {
            Problem.Text = "Type the price as a number.";
            return;
        }
        try
        {
            _logic.Add(ItemName.Text, price);
        }
        catch (ArgumentException problem)
        {
            Problem.Text = problem.Message;
            return;
        }
        ItemName.Clear();
        Price.Clear();
        ItemName.Focus();
        Refresh();
    }

    private void Bought_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        _logic.SetBought((Item)box.DataContext, box.IsChecked == true);
        Refresh();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        _logic.Remove((Item)((Button)sender).DataContext);
        Refresh();
    }
}
