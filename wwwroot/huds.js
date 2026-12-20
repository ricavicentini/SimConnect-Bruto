import './hud-components.js?v=parking-brake';
import './hud-layout.js';
import { renderAutopilot } from './hud-autopilot.js';

const statusLine = document.querySelector('#status');
const aircraftName = document.querySelector('#aircraft-name');
const rudderIndicator = document.querySelector('#rudder-indicator');
const aileronIndicator = document.querySelector('#aileron-indicator');
const elevatorIndicator = document.querySelector('#elevator-indicator');
const flapAngle = document.querySelector('#flaps-angle');
const flapPanel = flapAngle.closest('.flap-panel');
const landingGear = document.querySelector('#landing-gear');
const centerButtons = document.querySelectorAll('[data-center-trim]');
const autoCenter = document.querySelector('#rudder-release');
const autoCenterStatus = document.querySelector('#rudder-release-status');
const degrees = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 1 });
let canCenter = false;
const pendingCenters = new Set();
let savingAutoCenter = false;
let autoCenterState = null;

function renderAutoCenter() {
    autoCenter.disabled = savingAutoCenter || !autoCenterState?.available;
    if (savingAutoCenter) return;
    autoCenter.checked = autoCenterState?.enabled ?? false;
    const message = autoCenterState?.message ?? '';
    if (autoCenterStatus.textContent !== message) autoCenterStatus.textContent = message;
}

autoCenter.addEventListener('change', async () => {
    savingAutoCenter = true;
    renderAutoCenter();
    let errorMessage;
    try {
        const response = await fetch('/rudder/auto-center', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ enabled: autoCenter.checked })
        });
        const result = await response.json();
        if (!response.ok) throw new Error(result.message);
        autoCenterState = result;
    } catch (error) {
        errorMessage = error.message || 'Não foi possível atualizar a centralização automática.';
    } finally {
        savingAutoCenter = false;
        renderAutoCenter();
        if (errorMessage) autoCenterStatus.textContent = errorMessage;
    }
});

for (const button of centerButtons) {
    const status = document.getElementById(button.getAttribute('aria-describedby'));
    button.addEventListener('click', async () => {
        pendingCenters.add(button);
        button.disabled = true;
        status.textContent = 'Enviando…';
        try {
            const response = await fetch(`/${button.dataset.centerTrim}-trim/center`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: '{}'
            });
            const { message } = await response.json();
            status.textContent = message;
        } catch {
            status.textContent = 'Não foi possível obter a resposta do programa.';
        } finally {
            pendingCenters.delete(button);
            button.disabled = !canCenter;
        }
    });
}

function renderInstruments(hud) {
    rudderIndicator.value = hud?.rudderTrim;
    aileronIndicator.value = hud?.aileronTrim;
    elevatorIndicator.value = hud?.elevatorTrim;
    landingGear.value = {
        gear: hud?.gear,
        landingLights: hud?.landingLights,
        taxiLights: hud?.taxiLights,
        navLights: hud?.navLights,
        strobeLights: hud?.strobeLights,
        parkingBrake: hud?.parkingBrake
    };
    const flapDegrees = hud?.flapDegrees;
    const roundedFlaps = Math.round(flapDegrees * 10) / 10;
    const flapDisplay = Number.isFinite(flapDegrees) ? `${degrees.format(roundedFlaps || 0)}°` : '—';
    if (flapAngle.textContent !== flapDisplay) flapAngle.textContent = flapDisplay;
    flapPanel.dataset.range = flapDegrees >= 30 ? 'red'
        : flapDegrees >= 20 ? 'orange'
        : flapDegrees > 0 ? 'green'
        : 'neutral';
}

function showStatus(message, state) {
    if (statusLine.textContent !== message) statusLine.textContent = message;
    statusLine.dataset.state = state;
}

async function refresh() {
    try {
        const response = await fetch('/api/hud', { cache: 'no-store' });
        if (!response.ok) throw new Error(response.status);
        const hud = await response.json();
        showStatus(hud.isError || !hud.hasData ? hud.status : 'SimConnect conectado',
            hud.isError ? 'error' : hud.hasData ? 'online' : 'waiting');
        aircraftName.hidden = !hud.aircraft;
        aircraftName.textContent = hud.aircraft ?? '';
        renderInstruments(hud);
        renderAutopilot(hud.autopilot, hud.autopilot === undefined
            ? 'Reinicie o SimConnect Bruto no PC para carregar o piloto automático.' : undefined);
        canCenter = hud.rudderTrimAvailable;
        if (!savingAutoCenter) autoCenterState = hud.rudderRelease;
    } catch {
        showStatus('Sem conexão com o programa no PC.', 'error');
        aircraftName.hidden = true;
        renderInstruments(null);
        renderAutopilot(null, 'Sem conexão com o programa no PC.');
        canCenter = false;
        if (!savingAutoCenter) autoCenterState = null;
    } finally {
        for (const button of centerButtons) button.disabled = pendingCenters.has(button) || !canCenter;
        renderAutoCenter();
        setTimeout(refresh, 125);
    }
}
refresh();
