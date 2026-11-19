import { Navigate, Route, Routes } from 'react-router-dom';
import AiCommandCenter from './pages/ai/AiCommandCenter';
import JournalismSuitePage from './pages/journalism/JournalismSuitePage';

function App() {
  return (
    <Routes>
      <Route path="/ai" element={<AiCommandCenter />} />
      <Route path="/journalism" element={<JournalismSuitePage />} />
      <Route path="*" element={<Navigate to="/ai" replace />} />
    </Routes>
  );
}

export default App;