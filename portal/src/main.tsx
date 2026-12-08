import { boot } from './boot';
import './portal.css';

const container = document.getElementById('root');
if (container !== null) {
  boot(window, container);
}
