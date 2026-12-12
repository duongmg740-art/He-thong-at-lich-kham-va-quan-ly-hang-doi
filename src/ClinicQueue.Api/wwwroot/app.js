const form = document.querySelector("#booking-form");
const doctorSelect = document.querySelector("#doctor");
const slotSelect = document.querySelector("#slot");
const dateInput = document.querySelector("#visit-date");
const queueDoctorSelect = document.querySelector("#queue-doctor");
const queueDateInput = document.querySelector("#queue-date");
const message = document.querySelector("#form-message");
const appointmentResult = document.querySelector("#appointment-result");
const lookupForm = document.querySelector("#lookup-form");
const lookupMessage = document.querySelector("#lookup-message");
const lookupResult = document.querySelector("#lookup-result");
let signalConnection;
let appointmentPoll;
let lookedUpAppointmentId;

const today = new Date();
const localDate = (date) => {
  const offset = date.getTimezoneOffset() * 60_000;
  return new Date(date.getTime() - offset).toISOString().slice(0, 10);
};

dateInput.min = localDate(today);
dateInput.value = localDate(new Date(today.getTime() + 86_400_000));
queueDateInput.value = localDate(today);

async function requestJson(url, options) {
  const response = await fetch(url, options);
  const body = response.status === 204 ? "" : await response.text();
  const data = body ? JSON.parse(body) : null;
  if (!response.ok) {
    throw new Error(data?.message || "Không thể hoàn tất yêu cầu. Vui lòng thử lại.");
  }
  return data;
}

function showMessage(text, isError = false) {
  message.textContent = text;
  message.classList.toggle("error", isError);
}

function appendDoctors(select, doctors) {
  select.replaceChildren(new Option("Chọn bác sĩ", ""));
  for (const doctor of doctors) {
    const option = document.createElement("option");
    option.value = doctor.id;
    option.textContent = `${doctor.name} · ${doctor.specialty}`;
    select.append(option);
  }
}

async function loadDoctors() {
  const doctors = await requestJson("/doctors");
  appendDoctors(doctorSelect, doctors);
  appendDoctors(queueDoctorSelect, doctors);
}

async function loadSlots() {
  const doctorId = doctorSelect.value;
  if (!doctorId || !dateInput.value) {
    slotSelect.replaceChildren(new Option("Chọn bác sĩ và ngày trước", ""));
    slotSelect.disabled = true;
    return;
  }

  slotSelect.disabled = true;
  slotSelect.replaceChildren(new Option("Đang tải khung giờ...", ""));
  const slots = await requestJson(`/doctors/${doctorId}/slots?date=${encodeURIComponent(dateInput.value)}`);
  slotSelect.replaceChildren(new Option(
    slots.length ? "Chọn khung giờ còn trống" : "Ngày này chưa có khung giờ trống",
    ""
  ));
  for (const slot of slots) {
    const option = document.createElement("option");
    option.value = slot.id;
    option.textContent = `${new Date(slot.startsAt).toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" })} · còn ${slot.availableCount} chỗ`;
    slotSelect.append(option);
  }
  slotSelect.disabled = slots.length === 0;
}

function statusLabel(status) {
  return ({
    PendingNumber: "Đang cấp số",
    Waiting: "Đang chờ",
    Serving: "Đang khám",
    Completed: "Đã khám",
    Cancelled: "Đã hủy"
  })[status] || status;
}

async function loadQueue() {
  const doctorId = queueDoctorSelect.value;
  if (!doctorId) return;

  const date = queueDateInput.value || localDate(today);
  const queue = await requestJson(`/queues/${doctorId}?date=${encodeURIComponent(date)}`);
  document.querySelector("#serving-number").textContent = queue.currentServingNumber || "—";
  document.querySelector("#waiting-count").textContent = queue.waitingCount;
  document.querySelector("#queue-caption").textContent =
    `${queue.doctorName} · ${new Date(`${queue.date.slice(0, 10)}T00:00:00`).toLocaleDateString("vi-VN")}`;

  const list = document.querySelector("#queue-list");
  list.replaceChildren();
  if (!queue.waiting.length) {
    const empty = document.createElement("div");
    empty.className = "empty-state";
    empty.textContent = "Hiện chưa có bệnh nhân đang chờ.";
    list.append(empty);
    return;
  }

  for (const patient of queue.waiting) {
    const row = document.createElement("div");
    row.className = "queue-entry";
    const number = document.createElement("span");
    number.className = "queue-entry-number";
    number.textContent = patient.queueNumber ?? "—";
    const detail = document.createElement("span");
    const name = document.createElement("strong");
    name.textContent = "Lượt khám";
    const time = document.createElement("small");
    time.textContent = new Date(patient.startsAt).toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" });
    detail.append(name, time);
    const status = document.createElement("span");
    status.className = "queue-status";
    status.textContent = statusLabel(patient.status);
    row.append(number, detail, status);
    list.append(row);
  }
}

async function joinSelectedQueue() {
  if (!signalConnection ||
      signalConnection.state !== signalR.HubConnectionState.Connected ||
      !queueDoctorSelect.value ||
      !queueDateInput.value) {
    return;
  }

  await signalConnection.invoke(
    "JoinDoctorQueue",
    Number(queueDoctorSelect.value),
    `${queueDateInput.value}T00:00:00`
  );
}

function showAppointmentNumber(appointment) {
  const ticket = document.querySelector("#appointment-number");
  const help = document.querySelector("#ticket-help");
  ticket.textContent = appointment.queueNumber
    ? `A${String(appointment.queueNumber).padStart(3, "0")}`
    : "Đang cấp số...";
  help.textContent = appointment.queueNumber
    ? `Trạng thái hiện tại: ${statusLabel(appointment.status)}. Hãy lưu mã lịch hẹn để tra cứu.`
    : "Số thứ tự sẽ được cấp tự động trong giây lát.";
  if (appointment.status !== "PendingNumber" && appointmentPoll) {
    clearInterval(appointmentPoll);
    appointmentPoll = undefined;
  }
}

async function refreshAppointment(appointmentId, accessToken) {
  const appointment = await requestJson(`/appointments/${appointmentId}`, {
    headers: { "X-Appointment-Access-Token": accessToken }
  });
  showAppointmentNumber(appointment);
  return appointment;
}

function showLookupMessage(text, isError = false) {
  lookupMessage.textContent = text;
  lookupMessage.classList.toggle("error", isError);
}

function renderLookupAppointment(appointment) {
  lookedUpAppointmentId = appointment.id;
  lookupResult.hidden = false;
  document.querySelector("#lookup-details").textContent =
    `${appointment.doctorName} · ${new Date(appointment.startsAt).toLocaleString("vi-VN")} · ${statusLabel(appointment.status)}`;
  document.querySelector("#cancel-appointment").hidden =
    ["Cancelled", "Completed"].includes(appointment.status);
}

function startSignalR() {
  if (!window.signalR) return;
  signalConnection = new signalR.HubConnectionBuilder()
    .withUrl("/hubs/queue")
    .withAutomaticReconnect()
    .build();

  signalConnection.on("QueueUpdated", (update) => {
    if (update.appointmentId &&
        appointmentResult.dataset.appointmentId?.toLowerCase() === update.appointmentId.toLowerCase()) {
      showAppointmentNumber(update);
    }
    if (String(update.doctorId) === queueDoctorSelect.value &&
        update.queueDate.slice(0, 10) === queueDateInput.value) {
      loadQueue().catch((error) => showMessage(error.message, true));
    }
  });
  signalConnection.onreconnected(joinSelectedQueue);
  signalConnection.start()
    .then(joinSelectedQueue)
    .catch((error) => console.error("SignalR connection failed:", error));
}

doctorSelect.addEventListener("change", () => loadSlots().catch((error) => showMessage(error.message, true)));
dateInput.addEventListener("change", () => loadSlots().catch((error) => showMessage(error.message, true)));
lookupForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  lookupResult.hidden = true;
  showLookupMessage("");
  try {
    const appointmentId = lookupForm.elements.appointmentId.value.trim();
    const accessToken = lookupForm.elements.accessToken.value.trim();
    const appointment = await requestJson(`/appointments/${encodeURIComponent(appointmentId)}`, {
      headers: { "X-Appointment-Access-Token": accessToken }
    });
    renderLookupAppointment(appointment);
    showLookupMessage("Đã tìm thấy lịch hẹn.");
  } catch (error) {
    showLookupMessage(error.message, true);
  }
});

document.querySelector("#cancel-appointment").addEventListener("click", async (event) => {
  const button = event.currentTarget;
  button.disabled = true;
  try {
    const accessToken = lookupForm.elements.accessToken.value.trim();
    await requestJson(`/appointments/${encodeURIComponent(lookedUpAppointmentId)}`, {
      method: "DELETE",
      headers: { "X-Appointment-Access-Token": accessToken }
    });
    document.querySelector("#lookup-details").textContent = "Lịch hẹn đã được hủy.";
    button.hidden = true;
    showLookupMessage("Đã hủy lịch hẹn.");
    await loadSlots();
  } catch (error) {
    showLookupMessage(error.message, true);
  } finally {
    button.disabled = false;
  }
});

queueDoctorSelect.addEventListener("change", () => {
  joinSelectedQueue().catch((error) => console.error("Could not join queue:", error));
  loadQueue().catch((error) => showMessage(error.message, true));
});
queueDateInput.addEventListener("change", () => {
  joinSelectedQueue().catch((error) => console.error("Could not join queue:", error));
  loadQueue().catch((error) => showMessage(error.message, true));
});

form.addEventListener("submit", async (event) => {
  event.preventDefault();
  showMessage("");
  const button = form.querySelector("button[type=submit]");
  button.disabled = true;
  button.textContent = "Đang gửi yêu cầu...";
  try {
    const created = await requestJson("/appointments", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        patientName: form.elements.patientName.value,
        phone: form.elements.phone.value,
        slotId: Number(form.elements.slotId.value)
      })
    });
    const appointment = created.appointment;

    appointmentResult.hidden = false;
    appointmentResult.dataset.appointmentId = appointment.id;
    document.querySelector("#appointment-id").textContent = appointment.id;
    document.querySelector("#appointment-access-token").textContent = created.accessToken;
    lookupForm.elements.appointmentId.value = appointment.id;
    lookupForm.elements.accessToken.value = created.accessToken;
    document.querySelector("#appointment-details").textContent =
      `${appointment.doctorName} · ${new Date(appointment.startsAt).toLocaleString("vi-VN")}`;
    showAppointmentNumber(appointment);
    showMessage("Đặt lịch thành công. Hệ thống đang cấp số thứ tự.");
    appointmentResult.scrollIntoView({ behavior: "smooth", block: "center" });
    if (appointmentPoll) clearInterval(appointmentPoll);
    if (window.signalR && signalConnection?.state === signalR.HubConnectionState.Connected) {
      await signalConnection.invoke("WatchAppointment", appointment.id, created.accessToken);
    }
    const currentAppointment = await refreshAppointment(appointment.id, created.accessToken);
    if (currentAppointment.status === "PendingNumber") {
      appointmentPoll = setInterval(() => {
        refreshAppointment(appointment.id, created.accessToken)
          .catch((error) => showMessage(error.message, true));
      }, 3000);
    }
    await loadSlots();
  } catch (error) {
    showMessage(error.message, true);
  } finally {
    button.disabled = false;
    button.innerHTML = 'Xác nhận đặt lịch <span aria-hidden="true">→</span>';
  }
});

loadDoctors()
  .then(() => Promise.all([loadSlots(), loadQueue()]))
  .then(startSignalR)
  .catch((error) => showMessage(error.message, true));
