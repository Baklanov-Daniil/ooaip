namespace SpaceBattle.Lib.Test;

public class AdapterBuilderTestTest
{
    [Fact]
    public void SuccessfulGetAdapterBuilderTest()
    {
        var adapterBuilder = new AdapterBuilder(typeof(IUObject), typeof(IMovable));
        typeof(IMovable).GetProperties().ToList().ForEach(property => adapterBuilder.AddMembers(property));

        var imovableAdapter = @"public class IMovableAdapter : IMovable
    {
        private IUObject obj;

        public IMovableAdapter(IUObject obj) => this.obj = obj;

        public Vector Position
        {
            get => IoC.Resolve<Vector>(""GetPosition"", obj);
            set => IoC.Resolve<ICommand>(""SetPosition"", obj, value).Execute();
        }

        public Vector Velocity
        {
            get => IoC.Resolve<Vector>(""GetVelocity"", obj);

        }
    }";
        Assert.Equal(Normalize(imovableAdapter), Normalize(adapterBuilder.Build()));
    }

    private static string Normalize(string value) => string.Join(
        '\n',
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(line => line.TrimEnd()));
}
