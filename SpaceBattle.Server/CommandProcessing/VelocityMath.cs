using SpaceBattle.Lib;
namespace SpaceBattle.Server.CommandProcessing;
public static class VelocityMath
{
    public static Vector ClampMagnitude(Vector velocity, int maximum)
    {
        if (maximum <= 0)
            return new Vector(0, 0);
        var x = velocity[0];
        var y = velocity[1];
        var magnitude = Math.Sqrt((double)x * x + (double)y * y);
        if (magnitude <= maximum)
            return velocity;
        var scale = maximum / magnitude;
        var targetX = x * scale;
        var targetY = y * scale;
        var floorX = (int)Math.Floor(targetX);
        var floorY = (int)Math.Floor(targetY);
        var candidates = new List<(int X, int Y, double Error)>();
        for (var candidateX = floorX; candidateX <= floorX + 1; candidateX++)
        {
            for (var candidateY = floorY; candidateY <= floorY + 1; candidateY++)
            {
                if ((double)candidateX * candidateX + (double)candidateY * candidateY <= (double)maximum * maximum)
                {
                    var dx = candidateX - targetX;
                    var dy = candidateY - targetY;
                    candidates.Add((candidateX, candidateY, dx * dx + dy * dy));
                }
            }
        }
        var closest = candidates.MinBy(candidate => candidate.Error);
        return new Vector(closest.X, closest.Y);
    }
}
