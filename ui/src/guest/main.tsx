import React from 'react';
import ReactDOM from 'react-dom/client';
import '../design-system/tokens.css';
import '../remote/remote.css';
import './guest.css';
import { GuestApp } from './GuestApp';

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <GuestApp />
  </React.StrictMode>
);
