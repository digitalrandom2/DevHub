using MyApp;

namespace MyApp.Checks;

public static class AllChecks
{
    [Promise(1)]
    public static void Added_things_are_in_the_list()
    {
        var app = new AppLogic();
        app.Add("Rice", 2.50m);
        Expect.Equal("Rice", app.Items.Single().Name);
        Expect.Equal(2.50m, app.Items.Single().Price);
    }

    [Promise(2)]
    public static void The_total_leaves_out_bought_things()
    {
        var app = new AppLogic();
        app.Add("Rice", 2.50m);
        app.Add("Tea", 1.25m);
        Expect.Equal(3.75m, app.LeftToBuy);
        app.SetBought(app.Items[0], true);
        Expect.Equal(1.25m, app.LeftToBuy);
    }

    [Promise(3)]
    public static void Wrong_input_is_refused()
    {
        var app = new AppLogic();
        Expect.Throws(() => app.Add("  ", 1));
        Expect.Throws(() => app.Add("Rice", -1));
        Expect.Equal(0, app.Items.Count);
    }

    [Promise(4)]
    public static void The_list_survives_a_restart()
    {
        var app = new AppLogic();
        app.Add("Rice", 2.50m);
        app.SetBought(app.Items[0], true);
        Expect.True(new AppLogic().Items.Single().Bought, "the bought mark was lost");
    }
}
