using SpaceBattle.Lib;
using SpaceBattle.Server.Configuration;
using SpaceBattle.Server.Contracts;

namespace SpaceBattle.Server.Games;

public sealed partial class GameSession
{
    private void ResolveShipToShipCollisions(Dictionary<string, Vector> previousPositions)
    {
        for (var i = 0; i < _shipOrder.Count; i++)
        {

            for (var j = i + 1; j < _shipOrder.Count; j++)
            {

                var a = _ships[_shipOrder[i]];
                var b = _ships[_shipOrder[j]];
                if (!a.IsAlive || !b.IsAlive)
                    continue;
                var oldA = previousPositions[a.ShipId];
                var oldB = previousPositions[b.ShipId];
                var relX = oldA[0] - oldB[0];

                var relY = oldA[1] - oldB[1];
                var relVx = (a.Position[0] - oldA[0]) - (b.Position[0] - oldB[0]);
                var relVy = (a.Position[1] - oldA[1]) - (b.Position[1] - oldB[1]);
                if (!CollisionMath.CollideCircleCircle(relX, relY, relVx, relVy))
                    continue;
                ResolveShipPairCollision(a, b, oldA, oldB, relVx, relVy);
            }
        }
    }
    private void ResolveShipPairCollision(PlayerShip a, PlayerShip b, Vector oldA, Vector oldB, int relVx, int relVy)
    {
        var wasOverlapping = Distance(oldA, oldB) <= 2 * CollisionMath.CIRCLE_RADIUS;
        var isFreshImpact = !wasOverlapping && (relVx != 0 || relVy != 0);
        if (wasOverlapping)
        {
            var (nx, ny) = CollisionNormal(a.Position, b.Position);

            var midX = (a.Position[0] + b.Position[0]) / 2.0;
            var midY = (a.Position[1] + b.Position[1]) / 2.0;

            var push = 2 * CollisionMath.CIRCLE_RADIUS + 0.5;
            a.Position = new Vector((int)Math.Round(midX - nx * push), (int)Math.Round(midY - ny * push));
            b.Position = new Vector((int)Math.Round(midX + nx * push), (int)Math.Round(midY + ny * push));
        }
        else
        {
            a.Position = oldA;
            b.Position = oldB;
        }
        var (nx2, ny2) = CollisionNormal(a.Position, b.Position);
        var van = a.Velocity[0] * nx2 + a.Velocity[1] * ny2;

        var vbn = b.Velocity[0] * nx2 + b.Velocity[1] * ny2;
        if (van - vbn > 1e-9)

        {
            var da = vbn - van;

            var db = van - vbn;
            a.Velocity = new Vector(
                (int)Math.Round(a.Velocity[0] + da * nx2),
                (int)Math.Round(a.Velocity[1] + da * ny2));
            b.Velocity = new Vector(
                (int)Math.Round(b.Velocity[0] + db * nx2),
                (int)Math.Round(b.Velocity[1] + db * ny2));

        }
        if (!isFreshImpact)
            return;
        RecordEvent(
            "collision",
            a.Username,
            b.Username,
            (a.Position[0] + b.Position[0]) / 2,
            (a.Position[1] + b.Position[1]) / 2,
            $"{a.ShipId} and {b.ShipId} collided!");
        var damage = _rules.ShipCollisionDamage;

        if (damage <= 0)
            return;
        a.Hp = Math.Max(0, a.Hp - damage);
        b.Hp = Math.Max(0, b.Hp - damage);

        if (a.Hp == 0)
        {
            DestroyShip(a, b.Username);
        }

        if (b.Hp == 0)
        {
            DestroyShip(b, a.Username);

        }
    }
    private static (double X, double Y) CollisionNormal(Vector from, Vector to)
    {
        var dx = to[0] - from[0];
        var dy = to[1] - from[1];
        var length = Math.Sqrt(dx * dx + dy * dy);

        if (length < 1e-9)
            return (1.0, 0.0);

        return (dx / length, dy / length);
    }
    private static double Distance(Vector a, Vector b)
    {

        var dx = a[0] - b[0];
        var dy = a[1] - b[1];
        return Math.Sqrt(dx * dx + dy * dy);
    }
    private PlayerShip? FindCollidingEnemyShip(

        Projectile proj,
        Vector projectileOldPos,
        Dictionary<string, Vector> shipPreviousPositions)
    {
        foreach (var shipId in _shipOrder)
        {
            var target = _ships[shipId];
            if (string.Equals(target.Username, proj.OwnerUsername, StringComparison.Ordinal))
                continue;
            if (!target.IsAlive)
                continue;
            var shipOldPos = shipPreviousPositions[target.ShipId];
            var shipStepX = target.Position[0] - shipOldPos[0];
            var shipStepY = target.Position[1] - shipOldPos[1];

            var relX = projectileOldPos[0] - shipOldPos[0];
            var relY = projectileOldPos[1] - shipOldPos[1];
            var relVx = proj.Velocity[0] - shipStepX;
            var relVy = proj.Velocity[1] - shipStepY;

            if (CollisionMath.CollideCircleCircle(relX, relY, relVx, relVy))
                return target;
        }

        return null;
    }

}
