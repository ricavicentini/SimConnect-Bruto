const statusLine = document.querySelector('#controls-status');
const devices = document.querySelector('#devices');
const deviceTemplate = document.querySelector('#device-template');
const profileSelect = document.querySelector('#control-profile');
const profileStatus = document.querySelector('#profile-status');
const aircraftFilter = document.querySelector('#filter-aircraft');
const aircraftStatus = document.querySelector('#aircraft-status');
const eventList = document.querySelector('#control-events');
const emptyHistory = document.querySelector('#empty-history');
const localTime = new Intl.DateTimeFormat('pt-BR', {
    hour: '2-digit', minute: '2-digit', second: '2-digit', fractionalSecondDigits: 3
});
let previousSnapshot;
let connectedDevices = [];
let currentAircraft = null;
let profiles = null;
let profileOptions = null;
let selectedProfileId = null;
let savingProfile = false;

function sameDevice(first, second) {
    return first.trim().toLowerCase() === second.trim().toLowerCase();
}

function aircraftId(name) {
    return name?.toLowerCase().replace('-aircraft-', '-').replace(/[^a-z0-9]/g, '');
}

function matchesAircraft(profile, aircraft) {
    if (profile.aircraftPackage) {
        const packageId = aircraftId(profile.aircraftPackage);
        return packageId === aircraftId(aircraft.package) || packageId === aircraftId(aircraft.simObject);
    }
    return !profile.aircraftCategory || sameDevice(profile.aircraftCategory, aircraft.category);
}

function updateAircraft(aircraft) {
    currentAircraft = aircraft;
    aircraftFilter.disabled = !aircraft;
    const message = aircraft ? `Aeronave em voo · ${aircraft.title}` : 'Aeronave em voo indisponível. Exibindo todos os perfis.';
    if (message !== aircraftStatus.textContent) aircraftStatus.textContent = message;
}

function renderProfileOptions() {
    if (profiles === null) return;

    const choices = profiles
        .filter(profile => connectedDevices.some(device => sameDevice(device.name, profile.device))
            && (!currentAircraft || !aircraftFilter.checked || matchesAircraft(profile, currentAircraft)));
    const optionIds = choices.map(profile => profile.id).join(',');
    if (optionIds !== profileOptions) {
        profileSelect.replaceChildren(new Option('Selecione um perfil', ''));
        for (const profile of choices) {
            profileSelect.add(new Option(`${profile.name} · ${profile.scope} · ${profile.device}`, profile.id));
        }
        profileOptions = optionIds;
        profileStatus.textContent = choices.length > 0
            ? 'A seleção é compartilhada com o HUD.'
            : 'Nenhum perfil salvo encontrado para os controles e o filtro atuais.';
    }
    if (!savingProfile) {
        profileSelect.value = choices.some(profile => profile.id === selectedProfileId) ? selectedProfileId : '';
    }
    profileSelect.disabled = savingProfile || choices.length === 0;
}

function renderDevices() {
    const profile = profiles?.find(profile => profile.id === profileSelect.value);
    devices.replaceChildren(...connectedDevices.map(device => renderDevice(device, profile)));
}

profileSelect.addEventListener('change', async () => {
    savingProfile = true;
    profileSelect.disabled = true;
    profileStatus.textContent = 'Salvando a seleção…';
    try {
        const response = await fetch('/api/control-profile', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ profileId: profileSelect.value || null })
        });
        const result = await response.json();
        if (!response.ok) throw new Error(result.message);
        selectedProfileId = result.selectedProfileId;
        profileStatus.textContent = 'A seleção é compartilhada com o HUD.';
    } catch (error) {
        profileStatus.textContent = error.message || 'Não foi possível salvar a seleção.';
    } finally {
        savingProfile = false;
        previousSnapshot = undefined;
        renderProfileOptions();
        renderDevices();
    }
});
aircraftFilter.addEventListener('change', () => {
    renderProfileOptions();
    renderDevices();
});

async function loadProfiles() {
    try {
        const response = await fetch('/api/control-profiles', { cache: 'no-store' });
        if (!response.ok) throw new Error(response.status);
        profiles = await response.json();
        renderProfileOptions();
        renderDevices();
    } catch {
        profileStatus.textContent = 'Não foi possível ler os perfis neste PC.';
    }
}

function renderDevice({ id, name, buttonCount, buttons, pov }, profile) {
    const panel = deviceTemplate.content.cloneNode(true);
    panel.querySelector('h2').textContent = `${name} · Controle ${id + 1}`;
    const direction = panel.querySelector('.pov');
    direction.hidden = pov === null;
    if (pov !== null) direction.textContent = `POV · ${pov}`;

    const grid = panel.querySelector('.button-grid');
    const assignments = profile && sameDevice(name, profile.device) ? profile.buttons : null;
    grid.classList.toggle('has-profile', assignments !== null);
    for (let index = 0; index < buttonCount; index++) {
        const pressed = ((buttons >>> index) & 1) !== 0;
        const button = document.createElement('li');
        button.classList.toggle('pressed', pressed);
        const number = document.createElement('strong');
        number.textContent = `Botão ${index + 1}`;
        const state = document.createElement('span');
        state.textContent = pressed ? 'Pressionado' : 'Solto';
        button.append(number, state);
        if (assignments !== null) {
            const actions = document.createElement('span');
            actions.className = 'button-actions';
            actions.textContent = assignments[index + 1]?.join('\n') ?? 'Sem ação neste perfil';
            button.append(actions);
        }
        grid.append(button);
    }
    return panel;
}

function renderEvent({ time, device, deviceId, control, pressed }) {
    const item = document.createElement('li');
    const timestamp = document.createElement('time');
    timestamp.dateTime = time;
    timestamp.textContent = localTime.format(new Date(time));
    const state = document.createElement('strong');
    state.textContent = pressed ? 'Pressionado' : 'Solto';
    item.append(timestamp, state, `${device} · Controle ${deviceId + 1} · ${control}`);
    return item;
}

async function refreshControls() {
    try {
        const response = await fetch('/api/controls', { cache: 'no-store' });
        if (!response.ok) throw new Error(response.status);
        const snapshot = await response.text();
        if (snapshot === previousSnapshot) return;

        const { supported, devices: connected, events, aircraft, selectedProfileId: profileId } = JSON.parse(snapshot);
        if (!supported) {
            statusLine.textContent = 'A leitura de controles está disponível no PC com Windows.';
        } else if (connected.length === 0) {
            statusLine.textContent = 'Nenhum controle detectado. Conecte o yoke ao PC.';
        } else {
            statusLine.textContent = connected.length === 1
                ? '1 controle conectado ao PC.'
                : `${connected.length} controles conectados ao PC.`;
        }
        connectedDevices = connected;
        if (!savingProfile) selectedProfileId = profileId;
        updateAircraft(aircraft);
        renderProfileOptions();
        renderDevices();
        eventList.replaceChildren(...events.map(renderEvent));
        emptyHistory.hidden = events.length > 0;
        previousSnapshot = snapshot;
    } catch {
        previousSnapshot = undefined;
        statusLine.textContent = 'Sem conexão com o programa no PC. Tentando novamente…';
        updateAircraft(null);
        connectedDevices = [];
        profileSelect.disabled = true;
        devices.replaceChildren();
    } finally {
        setTimeout(refreshControls, 150);
    }
}

refreshControls();
loadProfiles();
