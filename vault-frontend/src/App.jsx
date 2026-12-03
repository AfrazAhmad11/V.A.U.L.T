import { BrowserRouter as Router, Routes, Route } from 'react-router-dom'
import Navbar from './components/Navbar'
import LandingPage from './pages/LandingPage'
import LoginPage from './pages/LoginPage'
import RegisterPage from './pages/RegisterPage'
import ProfilePage from './pages/ProfilePage'
import ShopPage from './pages/ShopPage'
import TournamentsPage from './pages/TournamentsPage'
import BracketPage from './pages/BracketPage'
import CreateTournamentPage from './pages/CreateTournamentPage'
import DisputesPage from './pages/DisputesPage'
import LeaderboardPage from './pages/LeaderboardPage'
import WalletPage from './pages/WalletPage'
import { PREVIEW_ONLY, PUBLIC_DEMO } from './api/config'

const demoUnavailable = <p role="status" style={{ padding: 24 }}>
  Unavailable in the public portfolio demo. No payments, credits, or real prizes.
</p>

const previewUnavailable = <p role="status" style={{ padding: 24 }}>
  This screen needs backend and database services that are not connected in this preview.
</p>

function App() {
  return (
    <Router>
      <Navbar previewOnly={PREVIEW_ONLY} />
      {PUBLIC_DEMO && <p role="status" style={{ padding: '8px 24px', margin: 0 }}>
        Portfolio demo only. No real money or prizes. Match administration is disabled.
      </p>}
      {PREVIEW_ONLY && <p role="status" style={{ padding: '8px 24px', margin: 0 }}>
        Frontend preview only. Backend and database are not connected; sign-in, registration, tournament data, and actions are unavailable.
      </p>}
      <Routes>
        {PREVIEW_ONLY ? <>
          <Route path="/" element={<TournamentsPage previewOnly />} />
          <Route path="/tournaments" element={<TournamentsPage previewOnly />} />
          <Route path="*" element={previewUnavailable} />
        </> : <>
        <Route path="/" element={PUBLIC_DEMO ? <TournamentsPage /> : <LandingPage />} />
        <Route path="/login" element={<LoginPage />} />
        <Route path="/register" element={<RegisterPage />} />
        <Route path="/profile" element={<ProfilePage />} />
        <Route path="/tournaments" element={<TournamentsPage />} />
        <Route path="/tournaments/create" element={PUBLIC_DEMO ? demoUnavailable : <CreateTournamentPage />} />
        <Route path="/tournaments/:id/bracket" element={<BracketPage />} />
        <Route path="/disputes" element={PUBLIC_DEMO ? demoUnavailable : <DisputesPage />} />
        <Route path="/leaderboard" element={<LeaderboardPage />} />
        <Route path="/shop" element={PUBLIC_DEMO ? demoUnavailable : <ShopPage />} />
        <Route path="/wallet" element={PUBLIC_DEMO ? demoUnavailable : <WalletPage />} />
        </>}
      </Routes>
    </Router>
  )
}

export default App
