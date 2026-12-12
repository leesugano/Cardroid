import React from 'react';
import ReactDOM from 'react-dom/client';
import '../design-system/tokens.css';
import './remote.css';
import { RemoteApp } from './RemoteApp';

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <RemoteApp />
  </React.StrictMode>
);
