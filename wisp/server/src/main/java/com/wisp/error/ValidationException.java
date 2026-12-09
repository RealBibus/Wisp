package com.wisp.error;

import org.springframework.http.HttpStatus;

import java.util.Map;




public class ValidationException extends ApiException {

    public ValidationException(Map<String, String> fields) {
        super(HttpStatus.UNPROCESSABLE_ENTITY, "VALIDATION_ERROR",
                "Проверьте правильность заполнения полей", fields);
    }
}
