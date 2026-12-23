#pragma once

namespace gmod::app {

// An error in plain words: what went wrong, and what the user can try, one "- " line each.
struct ErrorExplanation {
    const wchar_t* happened;
    const wchar_t* fixes;
};

// `message` is the technical error text and `activity` what the program was doing (see
// set_activity). Fixed text and no allocation, so it can be used after a crash.
ErrorExplanation explain_error(const char* message, const wchar_t* activity);

} // namespace gmod::app
