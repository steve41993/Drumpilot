// vsthost.dll (#110): Drumpilot's VST3 instrument host. A C API over the VST 3 SDK's hosting classes (MIT since 3.8).
//
// Threads: vh_load, vh_get_state, vh_set_state, vh_editor_* and vh_unload run on one thread that pumps Windows messages (plug-ins
// finish loading and draw there); vh_note, vh_pressure and vh_process run on the audio thread. Events go into the next vh_process.

#include "public.sdk/source/common/memorystream.h"
#include "public.sdk/source/vst/hosting/eventlist.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/parameterchanges.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "pluginterfaces/gui/iplugview.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include "pluginterfaces/vst/ivsteditcontroller.h"
#include "pluginterfaces/vst/ivstprocesscontext.h"

#include <windows.h>
#include <cstring>
#include <memory>
#include <string>

using namespace Steinberg;
using namespace Steinberg::Vst;

namespace {

HostApplication gHostApp;
const wchar_t* const kEditorClass = L"DrumpilotVstEditor";

struct Host;

// The editor's window: follows the plug-in's size requests.
class PlugFrame : public IPlugFrame
{
public:
	HWND window = nullptr;
	tresult PLUGIN_API resizeView (IPlugView* view, ViewRect* r) override
	{
		if (window)
		{
			RECT rect {0, 0, r->getWidth (), r->getHeight ()};
			AdjustWindowRectEx (&rect, GetWindowLong (window, GWL_STYLE), FALSE, GetWindowLong (window, GWL_EXSTYLE));
			SetWindowPos (window, nullptr, 0, 0, rect.right - rect.left, rect.bottom - rect.top, SWP_NOMOVE | SWP_NOZORDER);
		}
		return view->onSize (r);
	}
	tresult PLUGIN_API queryInterface (const TUID iid, void** obj) override
	{
		if (FUnknownPrivate::iidEqual (iid, IPlugFrame::iid) || FUnknownPrivate::iidEqual (iid, FUnknown::iid))
		{
			*obj = this;
			return kResultOk;
		}
		*obj = nullptr;
		return kNoInterface;
	}
	uint32 PLUGIN_API addRef () override { return 1; }
	uint32 PLUGIN_API release () override { return 1; }
};

struct Host
{
	VST3::Hosting::Module::Ptr module;
	IPtr<PlugProvider> provider;
	IPtr<IComponent> component;
	IPtr<IAudioProcessor> processor;
	IPtr<IEditController> controller;
	IPtr<IMidiMapping> midiMapping; // how the plug-in takes MIDI controllers (the hi-hat pedal)
	HostProcessData data;
	ProcessContext context {};
	EventList events;
	ParameterChanges parameters;
	int32 maxBlock = 0;
	std::string name;
	IPtr<IPlugView> view;
	PlugFrame frame;
	HWND window = nullptr;
};

void copy (const std::string& text, char* out, int length)
{
	if (out && length > 0)
		strncpy_s (out, length, text.c_str (), _TRUNCATE);
}

void closeEditor (Host* host)
{
	if (host->view)
	{
		host->view->removed ();
		host->view->setFrame (nullptr);
		host->view = nullptr;
	}
	if (host->window)
	{
		SetWindowLongPtr (host->window, GWLP_USERDATA, 0);
		DestroyWindow (host->window);
		host->window = nullptr;
	}
}

LRESULT CALLBACK editorProc (HWND window, UINT message, WPARAM w, LPARAM l)
{
	auto* host = reinterpret_cast<Host*> (GetWindowLongPtr (window, GWLP_USERDATA));
	if (host && message == WM_CLOSE)
	{
		closeEditor (host);
		return 0;
	}
	if (host && message == WM_SIZE && host->view && host->view->canResize () == kResultTrue)
	{
		ViewRect r {0, 0, LOWORD (l), HIWORD (l)};
		host->view->onSize (&r);
	}
	return DefWindowProc (window, message, w, l);
}

// A component's or controller's state as bytes.
template <typename T>
std::string stateOf (T* part)
{
	if (!part)
		return {};
	auto stream = owned (new MemoryStream ());
	if (part->getState (stream) != kResultOk)
		return {};
	return std::string (stream->getData (), static_cast<size_t> (stream->getSize ()));
}

} // namespace

extern "C" {

// Loads the first audio module class of a .vst3 (file or bundle folder) for stereo float processing at the rate, with blocks of at
// most maxBlock frames; null on failure (error says why).
__declspec (dllexport) void* vh_load (const char* path, double sampleRate, int maxBlock, char* error, int errorLength)
{
	PluginContextFactory::instance ().setPluginContext (&gHostApp);
	std::string why;
	auto host = std::make_unique<Host> ();
	host->module = VST3::Hosting::Module::create (path, why);
	if (!host->module)
	{
		copy (why.empty () ? "The file is not a VST3 plug-in" : why, error, errorLength);
		return nullptr;
	}
	auto factory = host->module->getFactory ();
	for (auto& info : factory.classInfos ())
		if (info.category () == kVstAudioEffectClass)
		{
			host->name = info.name ();
			host->provider = owned (new PlugProvider (factory, info, true));
			break;
		}
	if (!host->provider || !host->provider->initialize ())
	{
		copy ("The plug-in could not be started", error, errorLength);
		return nullptr;
	}
	host->component = host->provider->getComponentPtr ();
	host->controller = host->provider->getControllerPtr ();
	host->processor = U::cast<IAudioProcessor> (host->component);
	host->midiMapping = U::cast<IMidiMapping> (host->controller);
	if (!host->component || !host->processor || host->component->getBusCount (kAudio, kOutput) < 1)
	{
		copy ("The plug-in has no audio output", error, errorLength);
		return nullptr;
	}

	// The main output and the first event input on, every other bus off (multi-out kits keep their mix on the first one).
	for (int32 dir = 0; dir < 2; dir++)
		for (int32 type = 0; type < 2; type++)
		{
			auto count = host->component->getBusCount (type, dir);
			for (int32 i = 0; i < count; i++)
				host->component->activateBus (type, dir, i, i == 0 && ((type == kAudio && dir == kOutput) || (type == kEvent && dir == kInput)));
		}
	SpeakerArrangement stereo = SpeakerArr::kStereo;
	host->processor->setBusArrangements (nullptr, 0, &stereo, 1);

	ProcessSetup setup {kRealtime, kSample32, maxBlock, sampleRate};
	if (host->processor->setupProcessing (setup) != kResultOk)
	{
		copy ("The plug-in does not run at this sample rate", error, errorLength);
		return nullptr;
	}
	host->maxBlock = maxBlock;
	host->data.prepare (*host->component, maxBlock, kSample32);
	host->data.inputEvents = &host->events;
	host->data.inputParameterChanges = &host->parameters;
	host->data.processContext = &host->context;
	host->context.sampleRate = sampleRate;
	host->context.tempo = 120;
	host->context.state = ProcessContext::kTempoValid;
	if (host->component->setActive (true) != kResultOk)
	{
		copy ("The plug-in could not be activated", error, errorLength);
		return nullptr;
	}
	host->processor->setProcessing (true);
	return host.release ();
}

__declspec (dllexport) int vh_name (void* handle, char* name, int length)
{
	copy (static_cast<Host*> (handle)->name, name, length);
	return 1;
}

// A note on (velocity 1-127) or off (velocity 0) at a frame of the next block, on MIDI channel 10.
__declspec (dllexport) void vh_note (void* handle, int frame, int key, int velocity)
{
	auto* host = static_cast<Host*> (handle);
	Event e {};
	e.sampleOffset = frame;
	if (velocity > 0)
	{
		e.type = Event::kNoteOnEvent;
		e.noteOn.channel = 9;
		e.noteOn.pitch = static_cast<int16> (key);
		e.noteOn.velocity = velocity / 127.f;
		e.noteOn.noteId = -1;
	}
	else
	{
		e.type = Event::kNoteOffEvent;
		e.noteOff.channel = 9;
		e.noteOff.pitch = static_cast<int16> (key);
		e.noteOff.noteId = -1;
	}
	host->events.addEvent (e);
}

// Polyphonic pressure (0-1) on a key at a frame of the next block: how drum modules send a cymbal grab (choke).
__declspec (dllexport) void vh_pressure (void* handle, int frame, int key, float pressure)
{
	Event e {};
	e.sampleOffset = frame;
	e.type = Event::kPolyPressureEvent;
	e.polyPressure.channel = 9;
	e.polyPressure.pitch = static_cast<int16> (key);
	e.polyPressure.pressure = pressure;
	e.polyPressure.noteId = -1;
	static_cast<Host*> (handle)->events.addEvent (e);
}

// A raw MIDI message at a frame of the next block, as the drum module sent it: note on / off, polyphonic pressure (a cymbal grab) or
// a controller (the hi-hat pedal), which goes to the parameter the plug-in assigns to it (IMidiMapping). Others are ignored.
__declspec (dllexport) void vh_event (void* handle, int frame, int status, int data1, int data2)
{
	auto* host = static_cast<Host*> (handle);
	auto channel = static_cast<int16> (status & 0x0F);
	Event e {};
	e.sampleOffset = frame;
	switch (status & 0xF0)
	{
		case 0x90:
			if (data2 > 0)
			{
				e.type = Event::kNoteOnEvent;
				e.noteOn = {channel, static_cast<int16> (data1), 0.f, data2 / 127.f, 0, -1};
				host->events.addEvent (e);
				return;
			}
			[[fallthrough]];
		case 0x80:
			e.type = Event::kNoteOffEvent;
			e.noteOff = {channel, static_cast<int16> (data1), data2 / 127.f, -1, 0.f};
			host->events.addEvent (e);
			return;
		case 0xA0:
			e.type = Event::kPolyPressureEvent;
			e.polyPressure = {channel, static_cast<int16> (data1), data2 / 127.f, -1};
			host->events.addEvent (e);
			return;
		case 0xB0:
		{
			ParamID id = kNoParamId;
			if (!host->midiMapping || host->midiMapping->getMidiControllerAssignment (0, channel, static_cast<CtrlNumber> (data1), id) != kResultTrue)
				return;
			int32 index = 0, point = 0;
			if (auto* queue = host->parameters.addParameterData (id, index))
				queue->addPoint (frame, data2 / 127.0, point);
			return;
		}
		default:
			return;
	}
}

// Renders a block (frames <= maxBlock) into left and right; 1 on success.
__declspec (dllexport) int vh_process (void* handle, float* left, float* right, int frames)
{
	auto* host = static_cast<Host*> (handle);
	host->data.numSamples = frames;
	auto ok = host->processor->process (host->data) == kResultOk;
	host->context.projectTimeSamples += frames;
	host->context.continousTimeSamples += frames;
	host->events.clear ();
	host->parameters.clearQueue ();
	if (!ok || host->data.numOutputs < 1 || host->data.outputs[0].numChannels < 1)
		return 0;
	auto& bus = host->data.outputs[0];
	memcpy (left, bus.channelBuffers32[0], frames * sizeof (float));
	memcpy (right, bus.channelBuffers32[bus.numChannels > 1 ? 1 : 0], frames * sizeof (float));
	return 1;
}

// The plug-in's state (component and controller) into buffer; returns its size (call with a big enough buffer, or 0 to ask).
__declspec (dllexport) int vh_get_state (void* handle, char* buffer, int capacity)
{
	auto* host = static_cast<Host*> (handle);
	auto component = stateOf (host->component.get ());
	auto controller = stateOf (host->controller.get ());
	auto size = 8 + static_cast<int> (component.size () + controller.size ());
	if (buffer && capacity >= size)
	{
		auto c = static_cast<int32> (component.size ()), e = static_cast<int32> (controller.size ());
		memcpy (buffer, &c, 4);
		memcpy (buffer + 4, component.data (), c);
		memcpy (buffer + 4 + c, &e, 4);
		memcpy (buffer + 8 + c, controller.data (), e);
	}
	return size;
}

// Restores a state from vh_get_state; 1 on success.
__declspec (dllexport) int vh_set_state (void* handle, const char* data, int length)
{
	auto* host = static_cast<Host*> (handle);
	int32 c = 0, e = 0;
	if (length < 8)
		return 0;
	memcpy (&c, data, 4);
	if (c < 0 || 8 + c > length)
		return 0;
	memcpy (&e, data + 4 + c, 4);
	if (e < 0 || 8 + c + e > length)
		return 0;
	auto component = owned (new MemoryStream (const_cast<char*> (data + 4), c));
	if (c > 0 && host->component->setState (component) != kResultOk)
		return 0;
	if (host->controller && c > 0)
	{
		component->seek (0, IBStream::kIBSeekSet, nullptr);
		host->controller->setComponentState (component);
	}
	if (host->controller && e > 0)
	{
		auto controller = owned (new MemoryStream (const_cast<char*> (data + 8 + c), e));
		host->controller->setState (controller);
	}
	return 1;
}

// Shows the editor in a window of its own (owned by owner, an HWND or null) with the title (UTF-8); 1 if it is open.
__declspec (dllexport) int vh_editor_show (void* handle, void* owner, const char* title)
{
	auto* host = static_cast<Host*> (handle);
	if (host->window)
	{
		ShowWindow (host->window, SW_SHOWNORMAL);
		SetForegroundWindow (host->window);
		return 1;
	}
	if (!host->controller)
		return 0;
	host->view = owned (host->controller->createView (ViewType::kEditor));
	if (!host->view || host->view->isPlatformTypeSupported (kPlatformTypeHWND) != kResultTrue)
	{
		host->view = nullptr;
		return 0;
	}
	static bool registered = false;
	if (!registered)
	{
		WNDCLASSEXW wc {sizeof (wc)};
		wc.lpfnWndProc = editorProc;
		wc.hInstance = GetModuleHandleW (nullptr);
		wc.hCursor = LoadCursor (nullptr, IDC_ARROW);
		wc.lpszClassName = kEditorClass;
		RegisterClassExW (&wc);
		registered = true;
	}
	auto resizable = host->view->canResize () == kResultTrue;
	DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | (resizable ? WS_THICKFRAME | WS_MAXIMIZEBOX : 0);
	wchar_t wide[256] {};
	MultiByteToWideChar (CP_UTF8, 0, title, -1, wide, 255);
	host->window = CreateWindowExW (0, kEditorClass, wide, style, CW_USEDEFAULT, CW_USEDEFAULT, 800, 600,
	                                static_cast<HWND> (owner), nullptr, GetModuleHandleW (nullptr), nullptr);
	if (!host->window)
	{
		host->view = nullptr;
		return 0;
	}
	SetWindowLongPtr (host->window, GWLP_USERDATA, reinterpret_cast<LONG_PTR> (host));
	host->frame.window = host->window;
	host->view->setFrame (&host->frame);
	if (host->view->attached (host->window, kPlatformTypeHWND) != kResultOk)
	{
		closeEditor (host);
		return 0;
	}
	ViewRect r {};
	host->view->getSize (&r);
	RECT rect {0, 0, r.getWidth (), r.getHeight ()};
	AdjustWindowRectEx (&rect, style, FALSE, 0);
	SetWindowPos (host->window, nullptr, 0, 0, rect.right - rect.left, rect.bottom - rect.top, SWP_NOMOVE | SWP_NOZORDER);
	ShowWindow (host->window, SW_SHOWNORMAL);
	SetForegroundWindow (host->window);
	return 1;
}

__declspec (dllexport) int vh_editor_is_open (void* handle)
{
	return static_cast<Host*> (handle)->window ? 1 : 0;
}

__declspec (dllexport) void vh_editor_close (void* handle)
{
	closeEditor (static_cast<Host*> (handle));
}

__declspec (dllexport) void vh_unload (void* handle)
{
	auto* host = static_cast<Host*> (handle);
	closeEditor (host);
	host->processor->setProcessing (false);
	host->component->setActive (false);
	host->data.unprepare ();
	delete host;
}

} // extern "C"
