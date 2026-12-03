import { Link } from 'react-router-dom'
import './LandingPage.css'

const pathways = [
  {
    number: '01',
    title: 'Open tournaments',
    description: 'Discover community events and see what is ready for your next match.',
    link: '/tournaments',
    action: 'Explore events',
  },
  {
    number: '02',
    title: 'Campus showdowns',
    description: 'Find players and competitions connected to university communities.',
    link: '/tournaments',
    action: 'Find a campus event',
  },
  {
    number: '03',
    title: 'Player rankings',
    description: 'Follow tournament results and keep up with the competitive scene.',
    link: '/leaderboard',
    action: 'View leaderboard',
  },
]

const features = [
  {
    icon: '⌘',
    title: 'Follow every round',
    description: 'Clear brackets make it easy to see matchups, progression, and what comes next.',
  },
  {
    icon: '◎',
    title: 'Keep matches organized',
    description: 'Tournament pages bring event details, participants, and results together.',
  },
  {
    icon: '⌂',
    title: 'Play with your community',
    description: 'Connect around the games, campuses, and cities that bring players together.',
  },
]

function LandingPage() {
  return (
    <main id="main-content" className="vault-home">
      <section className="vault-hero">
        <div className="vault-hero-grid" aria-hidden="true" />
        <div className="vault-hero-copy">
          <p className="vault-eyebrow"><span /> Pakistan's competitive gaming community</p>
          <h1>Find your next<br /><span>great match.</span></h1>
          <p className="vault-hero-lead">
            Discover tournaments, follow the bracket, and meet the players building Pakistan's gaming community.
          </p>
          <div className="vault-hero-actions">
            <Link className="vault-button vault-button-primary" to="/tournaments">
              Explore tournaments <span aria-hidden="true">↗</span>
            </Link>
            <Link className="vault-button vault-button-secondary" to="/register">
              Create a player profile
            </Link>
          </div>
          <p className="vault-demo-note">
            Public demo <span aria-hidden="true">·</span> Payments and cash prizes are disabled
          </p>
        </div>

        <div className="vault-hero-art" role="img" aria-label="Illustrative tournament bracket preview">
          <div className="vault-art-glow" aria-hidden="true" />
          <div className="vault-preview-card">
            <div className="vault-preview-top">
              <span>V.A.U.L.T <b>/</b> MATCH CENTER</span>
              <span className="vault-preview-tag">BRACKET PREVIEW</span>
            </div>
            <div className="vault-preview-intro">
              <span className="vault-preview-kicker">EVERY ROUND, IN VIEW</span>
              <h2>One path.<br /><em>One champion.</em></h2>
              <p>Follow the competition from first match to final.</p>
            </div>
            <div className="vault-bracket">
              <div className="vault-bracket-round">
                <span className="vault-round-label">ROUND 1</span>
                <div className="vault-match"><span>PLAYER 01</span><strong>VS</strong><span>PLAYER 02</span></div>
                <div className="vault-match"><span>PLAYER 03</span><strong>VS</strong><span>PLAYER 04</span></div>
              </div>
              <div className="vault-bracket-round vault-bracket-middle">
                <span className="vault-round-label">SEMI FINAL</span>
                <div className="vault-match"><span>WINNER A</span><strong>VS</strong><span>WINNER B</span></div>
              </div>
              <div className="vault-bracket-round vault-bracket-final">
                <span className="vault-round-label">FINAL</span>
                <div className="vault-champion"><span aria-hidden="true">✦</span><b>THE FINAL</b></div>
              </div>
            </div>
            <div className="vault-preview-bottom">
              <span><i /> A clearer way to compete</span>
              <span>01 — 03</span>
            </div>
          </div>
          <div className="vault-float-chip vault-chip-top" aria-hidden="true"><span>⌘</span> COMMUNITY FIRST</div>
          <div className="vault-float-chip vault-chip-bottom" aria-hidden="true"><span>↗</span> YOUR NEXT MATCH STARTS HERE</div>
        </div>
      </section>

      <section className="vault-section vault-pathways">
        <div className="vault-section-heading">
          <p className="vault-eyebrow">A PLACE FOR EVERY PLAYER</p>
          <h2>Choose your way in.</h2>
          <p>Whether you are here to compete, represent your campus, or follow the standings, start here.</p>
        </div>
        <div className="vault-pathway-grid">
          {pathways.map((item) => (
            <article className="vault-pathway-card" key={item.number}>
              <span className="vault-card-number">{item.number}</span>
              <h3>{item.title}</h3>
              <p>{item.description}</p>
              <Link to={item.link}>{item.action} <span aria-hidden="true">→</span></Link>
            </article>
          ))}
        </div>
      </section>

      <section className="vault-feature-section">
        <div className="vault-feature-inner">
          <div className="vault-feature-heading">
            <p className="vault-eyebrow">BUILT AROUND THE GAME</p>
            <h2>More than a tournament list.</h2>
            <p>V.A.U.L.T. brings the details that matter together, so players can focus on the competition.</p>
          </div>
          <div className="vault-feature-grid">
            {features.map((feature) => (
              <article className="vault-feature-card" key={feature.title}>
                <span className="vault-feature-icon" aria-hidden="true">{feature.icon}</span>
                <h3>{feature.title}</h3>
                <p>{feature.description}</p>
              </article>
            ))}
          </div>
        </div>
      </section>

      <section className="vault-board-callout">
        <div className="vault-board-mark" aria-hidden="true">⬡</div>
        <div>
          <p className="vault-eyebrow">TOURNAMENT BOARD</p>
          <h2>Ready for the next event?</h2>
          <p>Open the board to see tournaments as organizers publish them.</p>
        </div>
        <Link className="vault-button vault-button-primary" to="/tournaments">
          View tournaments <span aria-hidden="true">↗</span>
        </Link>
      </section>

      <section className="vault-final-cta">
        <p className="vault-eyebrow">STEP INTO THE ARENA</p>
        <h2>Your next match<br /><span>starts here.</span></h2>
        <p>Create your player profile and find your place in the community.</p>
        <div className="vault-hero-actions">
          <Link className="vault-button vault-button-primary" to="/register">Join V.A.U.L.T. <span aria-hidden="true">↗</span></Link>
          <Link className="vault-button vault-button-secondary" to="/login">Sign in</Link>
        </div>
      </section>

      <footer className="vault-home-footer">
        <Link to="/" className="vault-footer-brand"><span aria-hidden="true">⬡</span> V.A.U.L.T.</Link>
        <span>Discover. Compete. Belong.</span>
        <span className="vault-footer-note">Public demo · Payments and cash prizes are disabled</span>
      </footer>
    </main>
  )
}

export default LandingPage
