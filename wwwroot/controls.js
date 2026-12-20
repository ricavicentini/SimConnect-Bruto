const statusLine = document.querySelector('#controls-status');
const tabs = [...document.querySelectorAll('.control-tabs [role="tab"]')];
const controlContent = document.querySelector('#control-content');
const emptyDevices = document.querySelector('#empty-devices');
const devices = document.querySelector('#devices');
const deviceTemplate = document.querySelector('#device-template');
const profileSelect = document.querySelector('#control-profile');
const profileStatus = document.querySelector('#profile-status');
const aircraftFilter = document.querySelector('#filter-aircraft');
const aircraftStatus = document.querySelector('#aircraft-status');
const eventList = document.querySelector('#control-events');
const emptyHistory = document.querySelector('#empty-history');
const copyProfile = document.querySelector('#export-to-profile');
const createProfile = document.querySelector('#export-new-profile');
const copyDialog = document.querySelector('#profile-export-dialog');
const copyForm = document.querySelector('#profile-export-form');
const destinationField = document.querySelector('#profile-destination-field');
const destinationSelect = document.querySelector('#profile-destination');
const exportName = document.querySelector('#profile-export-name');
const copyStatus = document.querySelector('#profile-export-status');
const copySubmit = document.querySelector('#profile-export-submit');
const localTime = new Intl.DateTimeFormat('pt-BR', {
    hour: '2-digit', minute: '2-digit', second: '2-digit', fractionalSecondDigits: 3
});
let previousSnapshot;
let connectedDevices = [];
let recentEvents = [];
let activeCategory = 'yoke';
let categoryChosen = false;
let currentAircraft = null;
let profiles = null;
let profileOptions = null;
let selectedProfileId = null;
let savingProfile = false;
let exportSource = null;
let exportRequest = null;

function sameDevice(first, second) {
    return first.trim().toLowerCase() === second.trim().toLowerCase();
}

function deviceCategory(name) {
    const normalized = name.toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
    if (/\bthrottle\b|\bquadrant\b|\btwcs\b|\bhoneycomb bravo\b|\btca quadrant\b|\bbravo\b/.test(normalized))
        return 'throttle';
    if (/\bx\s*56\b|\brhino\b/.test(normalized)) return 'x56';
    if (/\byoke\b|\bhoneycomb alpha\b|\balpha flight controls\b|\bvelocityone flight\b/.test(normalized)
        && !/\bstick\b/.test(normalized)) return 'yoke';
    if (/\bjoystick\b|\bstick\b|\bflightstick\b|\bhotas\b|\bx\s*52\b|\bt\s*16000m?\b|\bextreme 3d\b|\bsidewinder\b/.test(normalized))
        return 'joystick';
    return 'other';
}

function renderTabs() {
    for (const tab of tabs) {
        const category = tab.dataset.category;
        const count = connectedDevices.filter(device => deviceCategory(device.name) === category).length;
        const selected = category === activeCategory;
        tab.querySelector('span').textContent = count;
        tab.setAttribute('aria-selected', String(selected));
        tab.tabIndex = selected ? 0 : -1;
        const panel = document.getElementById(tab.getAttribute('aria-controls'));
        panel.hidden = !selected;
        if (selected && controlContent.parentElement !== panel) panel.append(controlContent);
    }
}

function activateTab(tab) {
    activeCategory = tab.dataset.category;
    categoryChosen = true;
    renderTabs();
    renderProfileOptions();
    renderDevices();
    renderHistory();
}

function selectTabFromLocation() {
    const tab = tabs.find(tab => tab.hash === location.hash);
    if (tab) activateTab(tab);
}

function navigateToTab(tab) {
    if (location.hash !== tab.hash) history.pushState(null, '', tab.hash);
    activateTab(tab);
}

for (const tab of tabs) {
    tab.addEventListener('click', event => {
        event.preventDefault();
        navigateToTab(tab);
    });
    tab.addEventListener('keydown', event => {
        const index = tabs.indexOf(tab);
        const next = {
            ArrowLeft: (index + tabs.length - 1) % tabs.length,
            ArrowRight: (index + 1) % tabs.length,
            Home: 0,
            End: tabs.length - 1,
            ' ': index
        }[event.key];
        if (next === undefined) return;
        event.preventDefault();
        navigateToTab(tabs[next]);
        tabs[next].focus();
    });
}
window.addEventListener('hashchange', selectTabFromLocation);
window.addEventListener('popstate', () => {
    const tab = tabs.find(tab => tab.hash === location.hash) ?? tabs[0];
    activateTab(tab);
});

function profileLabel(profile) {
    return `${profile.name} · ${profile.scope} · ${profile.device}`;
}

function destinationsFor(source) {
    return profiles.filter(profile => profile.id !== source.id && sameDevice(profile.device, source.device));
}

function renderProfileActions() {
    const source = profiles?.find(profile => profile.id === profileSelect.value);
    createProfile.disabled = profileSelect.disabled || !source;
    copyProfile.disabled = createProfile.disabled || destinationsFor(source).length === 0;
}

function openCopyDialog(copyToDestination) {
    exportSource = profiles?.find(profile => profile.id === profileSelect.value);
    if (!exportSource) return;

    document.querySelector('#profile-export-heading').textContent = copyToDestination
        ? 'Exportar para outro perfil' : 'Exportar como novo perfil';
    document.querySelector('#profile-export-source').textContent = profileLabel(exportSource);
    document.querySelector('#profile-export-details').textContent = copyToDestination
        ? 'Exporta os botões e o POV dos comandos em comum e mantém os eixos do destino.'
        : 'Exporta os botões e o POV do perfil selecionado para um novo perfil da mesma categoria.';
    destinationField.hidden = !copyToDestination;
    destinationSelect.replaceChildren();
    if (copyToDestination) {
        for (const destination of destinationsFor(exportSource)) {
            destinationSelect.add(new Option(profileLabel(destination), destination.id));
        }
    }
    copyStatus.textContent = '';
    suggestExportName();
    copyDialog.showModal();
}

function suggestExportName() {
    const baseProfile = profiles.find(profile => profile.id === destinationSelect.value) ?? exportSource;
    exportName.value = `${baseProfile.name} - exportado`;
    copyStatus.textContent = '';
}

copyProfile.addEventListener('click', () => openCopyDialog(true));
createProfile.addEventListener('click', () => openCopyDialog(false));
destinationSelect.addEventListener('change', suggestExportName);
document.querySelector('#profile-export-close').addEventListener('click', () => copyDialog.close());
copyDialog.addEventListener('close', () => exportRequest?.abort());

copyForm.addEventListener('submit', async event => {
    event.preventDefault();
    const name = exportName.value.trim();
    const request = new AbortController();
    exportRequest = request;
    copySubmit.disabled = true;
    copyStatus.textContent = 'Preparando o XML…';
    try {
        const response = await fetch('/api/control-profiles/export', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            signal: request.signal,
            body: JSON.stringify({ sourceId: exportSource.id, destinationId: destinationSelect.value || null, name })
        });
        if (!response.ok) {
            const { message } = await response.json();
            copyStatus.textContent = message ?? 'Não foi possível preparar o XML.';
            return;
        }

        const link = document.createElement('a');
        const url = URL.createObjectURL(await response.blob());
        link.href = url;
        link.download = `${name}.xml`;
        document.body.append(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);

        const copied = response.headers.get('X-Exported-Bindings');
        const skipped = Number(response.headers.get('X-Skipped-Bindings'));
        copyStatus.textContent = `XML pronto para importar · ${copied} atribuições exportadas`
            + (skipped > 0 ? ` · ${skipped} incompatíveis` : '');
    } catch (error) {
        if (error.name !== 'AbortError')
            copyStatus.textContent = 'Não foi possível preparar o XML. Verifique a conexão com o painel.';
    } finally {
        exportRequest = null;
        copySubmit.disabled = false;
    }
});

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
        .filter(profile => connectedDevices.some(device => deviceCategory(device.name) === activeCategory
            && sameDevice(device.name, profile.device))
            && (!currentAircraft || !aircraftFilter.checked || matchesAircraft(profile, currentAircraft)));
    const optionIds = choices.map(profile => profile.id).join(',');
    if (optionIds !== profileOptions) {
        profileSelect.replaceChildren(new Option('Selecione um perfil', ''));
        for (const profile of choices) {
            profileSelect.add(new Option(profileLabel(profile), profile.id));
        }
        profileOptions = optionIds;
        profileStatus.textContent = choices.length > 0
            ? 'A seleção é compartilhada com o HUD.'
            : 'Nenhum perfil salvo encontrado nesta aba para os controles e o filtro atuais.';
    }
    if (!savingProfile) {
        profileSelect.value = choices.some(profile => profile.id === selectedProfileId) ? selectedProfileId : '';
    }
    profileSelect.disabled = savingProfile || choices.length === 0;
    renderProfileActions();
}

function renderDevices() {
    const profile = profiles?.find(profile => profile.id === profileSelect.value);
    const visibleDevices = connectedDevices.filter(device => deviceCategory(device.name) === activeCategory);
    devices.replaceChildren(...visibleDevices.map(device => renderDevice(device, profile)));
    emptyDevices.hidden = visibleDevices.length > 0;
}

function renderHistory() {
    const events = recentEvents.filter(event => deviceCategory(event.device) === activeCategory);
    eventList.replaceChildren(...events.map(renderEvent));
    emptyHistory.hidden = events.length > 0;
}

profileSelect.addEventListener('change', async () => {
    savingProfile = true;
    profileSelect.disabled = true;
    renderProfileActions();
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

function renderDevice({ id, name, buttonCount, buttons, buttonStates, pov }, profile) {
    const panel = deviceTemplate.content.cloneNode(true);
    panel.querySelector('h2').textContent = `${name} · Controle ${id + 1}`;
    const direction = panel.querySelector('.pov');
    direction.hidden = pov === null;
    if (pov !== null) direction.textContent = `POV · ${pov}`;

    const buttonStatus = panel.querySelector('.device-button-status');
    buttonStatus.textContent = buttonCount ? `${buttonCount} botões detectados` : 'O dispositivo não informou botões disponíveis.';
    buttonStatus.hidden = false;
    const grid = panel.querySelector('.button-grid');
    const assignments = profile && sameDevice(name, profile.device) ? profile.buttons : null;
    grid.classList.toggle('has-profile', assignments !== null);
    for (let index = 0; index < buttonCount; index++) {
        const pressed = buttonStates?.[index] ?? (index < 32 && ((buttons >>> index) & 1) !== 0);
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
            statusLine.textContent = 'Nenhum controle detectado. Conecte um dispositivo de voo ao PC.';
        } else {
            statusLine.textContent = connected.length === 1
                ? '1 controle conectado ao PC.'
                : `${connected.length} controles conectados ao PC.`;
        }
        connectedDevices = connected;
        recentEvents = events;
        if (!categoryChosen && connected.length > 0) {
            const preferred = connected.find(device => deviceCategory(device.name) === activeCategory) ?? connected[0];
            activeCategory = deviceCategory(preferred.name);
            categoryChosen = true;
        }
        if (!savingProfile) selectedProfileId = profileId;
        updateAircraft(aircraft);
        renderTabs();
        renderProfileOptions();
        renderDevices();
        renderHistory();
        previousSnapshot = snapshot;
    } catch {
        previousSnapshot = undefined;
        statusLine.textContent = 'Sem conexão com o programa no PC. Tentando novamente…';
        updateAircraft(null);
        connectedDevices = [];
        renderTabs();
        profileSelect.disabled = true;
        renderProfileActions();
        renderDevices();
    } finally {
        setTimeout(refreshControls, 150);
    }
}

renderTabs();
selectTabFromLocation();
refreshControls();
loadProfiles();
