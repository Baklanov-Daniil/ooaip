const radians = Math.PI / 180;
const clamp = (value, min, max) => Math.max(min, Math.min(max, value));
const length = vector => Math.hypot(vector[0], vector[1]);
const difference = (a, b) => [a[0] - b[0], a[1] - b[1]];

function normalized(vector) {
  const magnitude = length(vector);
  return magnitude ? vector.map(value => value / magnitude) : [0, 0];
}
function angleOf(vector) { return Math.atan2(vector[1], vector[0]) / radians; }
function angleDifference(a, b) { return ((a - b + 540) % 360 + 360) % 360 - 180; }
function shipAngle(ship) {
  const [numerator, denominator] = (ship.angle || '0/1').split('/').map(Number);
  return denominator ? 360 * numerator / denominator : 0;
}

// Each pilot retains its orbit direction and decisions across simulation updates.
export function planFlight(ship, snapshot, pilot, now) {
  const enemies = snapshot.ships.filter(other => other.username !== ship.username && other.is_alive);
  if (!ship.is_alive || !enemies.length) return [];
  const distanceTo = other => length(difference(other.position, ship.position));
  const nearest = enemies.reduce((best, other) => distanceTo(other) < distanceTo(best) ? other : best);
  const currentTarget = enemies.find(other => other.ship_id === pilot.target);
  const target = currentTarget && distanceTo(currentTarget) < distanceTo(nearest) * 1.3 ? currentTarget : nearest;
  pilot.target = target.ship_id;

  if (!pilot.nextDecision || now >= pilot.nextDecision) {
    pilot.nextDecision = now + 1800 + Math.random() * 1800;
    if (Math.random() < .22) pilot.orbit *= -1;
    pilot.range = 7 + Math.random() * 4;
  }
  const relative = difference(target.position, ship.position);
  const distance = Math.max(1, length(relative));
  const direction = normalized(relative);
  const retreat = ship.hp / Math.max(1, ship.max_hp) < .28;
  const radial = retreat ? -1 : clamp((distance - pilot.range) / 5, -1, 1);
  let desired = [
    direction[0] * radial - direction[1] * pilot.orbit * .8,
    direction[1] * radial + direction[0] * pilot.orbit * .8
  ];

  // Steer away from nearby projectiles and the arena boundary.
  for (const shot of snapshot.projectiles || []) {
    if (shot.owner === ship.username) continue;
    const offset = difference(ship.position, shot.position);
    const distance = length(offset);
    if (distance > 0 && distance < 7) {
      const away = normalized(offset);
      desired[0] += away[0] * (7 - distance) / 3;
      desired[1] += away[1] * (7 - distance) / 3;
    }
  }
  const bounds = [snapshot.arena?.half_width || 22, snapshot.arena?.half_height || 14];
  desired = desired.map((value, axis) => {
    const margin = bounds[axis] - Math.abs(ship.position[axis]);
    return value - Math.sign(ship.position[axis]) * Math.max(0, 4 - margin) / 2;
  });
  const directionOfTravel = normalized(desired);
  const targetSpeed = retreat ? 3 : 2;
  const velocity = directionOfTravel.map(value => value * targetSpeed);
  const currentVelocity = ship.velocity || [0, 0];
  const change = difference(velocity, currentVelocity);
  const changeLength = length(change);
  const nextVelocity = currentVelocity.map((value, axis) =>
    value + change[axis] * Math.min(1, 1.4 / Math.max(.001, changeLength)));

  // Use the target's observed motion when choosing the next facing direction.
  const leadTime = clamp(distance / 3, 0, 4);
  const aim = [
    relative[0] + (target.velocity?.[0] || 0) * leadTime,
    relative[1] + (target.velocity?.[1] || 0) * leadTime
  ];
  const heading = angleOf(aim);
  const current = shipAngle(ship);
  const delta = Math.round(angleDifference(heading, current) / 45);
  const actions = [];
  if (delta) actions.push(['Rotate', { delta: clamp(delta, -2, 2) }]);
  if (ship.fuel !== 0 && length(change) > .8 && length(nextVelocity) > .15) {
    actions.push(['Thrust', { speed: length(nextVelocity), angle: angleOf(nextVelocity) }]);
  }
  if (Math.abs(angleDifference(heading, current)) <= 23 && now >= (pilot.nextShot || 0)) {
    actions.push(['Fire', {}]);
  }
  return actions;
}

export function recordFlightAction(pilot, type, now) {
  if (type === 'Fire') pilot.nextShot = now + 650 + Math.random() * 350;
}

export function createPilot(index) {
  return { orbit: index % 2 ? -1 : 1, range: 9 };
}
