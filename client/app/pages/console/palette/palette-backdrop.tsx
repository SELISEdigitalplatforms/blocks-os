/**
 * Particle positions, worked out once rather than with `Math.random()` so the field looks the
 * same on every open and in every test run. Negative delays start each one mid-drift, so the
 * header is already quietly moving when the palette opens instead of filling up from empty.
 */
const PARTICLES = Array.from({ length: 12 }, (_, index) => ({
  left: (index * 41 + 7) % 100,
  bottom: (index * 29) % 50,
  duration: 10 + ((index * 7) % 6),
  delay: -((index * 11) % 12),
}));

/**
 * The dashboard's checker pattern and sparse primary-colored particles, confined above the
 * search input. CSS handles the decoration and reduced motion without an animation loop.
 */
export function PaletteBackdrop() {
  return (
    <div aria-hidden className="command-palette-field">
      {PARTICLES.map((particle, index) => (
        <span
          key={index}
          className="command-palette-particle"
          style={{
            left: `${particle.left}%`,
            bottom: `${particle.bottom}%`,
            animationDuration: `${particle.duration}s`,
            animationDelay: `${particle.delay}s`,
          }}
        />
      ))}
    </div>
  );
}
