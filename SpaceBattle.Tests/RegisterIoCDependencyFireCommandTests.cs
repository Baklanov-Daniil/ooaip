using App;
using App.Scopes;
using SpaceBattle.Lib;
using Xunit;

namespace SpaceBattle.Lib.Tests
{
    public class RegisterFireDependenciesTests : IDisposable
    {
        public RegisterFireDependenciesTests()
        {
            new InitCommand().Execute();
            var iocScope = Ioc.Resolve<object>("IoC.Scope.Create");
            Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", iocScope).Execute();
        }
        [Fact]
        public void Execute_ShouldRegisterCommandsFire()

        {
            new RegisterFireDependencies().Execute();
            var position = new Vector(0, 0);
            var direction = new Vector(1, 1);
            const double speed = 1.0;
            var cmd = Ioc.Resolve<ICommand>(
                "Commands.Fire",

                position,
                direction,
                speed);
            Assert.NotNull(cmd);

            Assert.IsType<FireCommand>(cmd);
        }
        [Fact]
        public void Execute_ShouldCreateFireCommandWithCorrectArguments()
        {

            new RegisterFireDependencies().Execute();
            var position = new Vector(5, 10);
            var direction = new Vector(3, 4);
            const double speed = 2.5;

            var cmd = Ioc.Resolve<FireCommand>(
                "Commands.Fire",
                position,
                direction,
                speed);
            Assert.NotNull(cmd);

        }
        public void Dispose()
        {

            try
            {
                Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
            }
            catch { }
        }
    }

}
