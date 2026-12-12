import React from 'react';
import ReactDOM from 'react-dom/client';
import '../design-system/tokens.css';
import './tv.css';
import { TvApp } from './TvApp';

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <TvApp />
  </React.StrictMode>
);
