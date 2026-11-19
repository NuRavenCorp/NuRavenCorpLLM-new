import { Navigate, Route, Routes } from 'react-router-dom';
import AiCommandCenter from './pages/ai/AiCommandCenter';
import JournalismSuitePage from './pages/journalism/JournalismSuitePage';
import LoginPage from './pages/LoginPage';
import ProtectedRoute from './components/common/ProtectedRoute';

function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/ai" element={
        <ProtectedRoute><AiCommandCenter /></ProtectedRoute>
      } />
      <Route path="/journalism" element={
        <ProtectedRoute><JournalismSuitePage /></ProtectedRoute>
      } />
      <Route path="*" element={<Navigate to="/ai" replace />} />
    </Routes>
  );
}

export default App;