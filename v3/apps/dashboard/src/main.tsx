import { render } from 'preact';
import { App } from './App';
import '@ui/tokens.css';
import './styles.css';

render(<App />, document.getElementById('app')!);
