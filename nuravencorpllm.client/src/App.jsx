import { Navigate, Route, Routes } from 'react-router-dom';
import AiCommandCenter from './pages/ai/AiCommandCenter';
import JournalismSuitePage from './pages/journalism/JournalismSuitePage';
import AssistantPage from './pages/AssistantPage';
import LearningPage from './pages/LearningPage';
import NeurocentricPage from './pages/NeurocentricPage';
import LoginPage from './pages/LoginPage';
import ProtectedRoute from './components/common/ProtectedRoute';

function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/ai" element={<ProtectedRoute><AiCommandCenter /></ProtectedRoute>} />
      <Route path="/assistant" element={<ProtectedRoute><AssistantPage /></ProtectedRoute>} />
      <Route path="/journalism" element={<ProtectedRoute><JournalismSuitePage /></ProtectedRoute>} />
      <Route path="/learning" element={<ProtectedRoute><LearningPage /></ProtectedRoute>} />
      <Route path="/neurocentric" element={<ProtectedRoute><NeurocentricPage /></ProtectedRoute>} />
      <Route path="*" element={<Navigate to="/ai" replace />} />
    </Routes>
  );
}

export default App;