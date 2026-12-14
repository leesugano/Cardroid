// Owner's full remote on cardroid.leesugano.space/controle: the same RemoteApp as the MI 8 Lite,
// talking to the car through the relay instead of Bluetooth.
import React from 'react';
import ReactDOM from 'react-dom/client';
import '../design-system/tokens.css';
import './remote.css';
import { RemoteApp } from './RemoteApp';
import { transport } from '../protocol/transport';

transport.useRelay();

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <RemoteApp />
  </React.StrictMode>
);
